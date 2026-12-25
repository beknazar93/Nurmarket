using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Devices;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>
/// 2026-12-25 (владелец: «да делай список касс и heartbeat», как у UMAG): окно программы владельца «Кассы магазина» — каждая касса, которая шлёт сигнал
/// (<see cref="DeviceHeartbeat"/>): имя, касса, сотрудник, версия (ниже версии этой программы — «устарела, обновите»), «На связи» / «Связь была N мин назад»
/// (статус online с сервера, время — по часам сервера <see cref="ServerClock"/>). «Обновить» (и F5, и само раз в минуту, пока окно открыто), «Забыть устройство» — только владельцу, с подтверждением.
/// Сервер без адреса (404) — «Сервер пока не поддерживает список касс». Собрано в коде отдельным файлом (точка входа в OwnerShellWindow — одна строка меню),
/// карточки вместо таблицы: на 1024×600 и в сенсорном виде ничего не налезает, длинные киргизские надписи переносятся. Цвета и шрифты — из темы.
/// </summary>
public sealed class ShopDevicesWindow : Window, IOwnerSection
{
    private readonly Func<CancellationToken, Task<ShopDevicesResult>> _load;
    private readonly Func<string, CancellationToken, Task<bool>> _forget;
    private readonly Func<ShopDevice, Task<bool>> _confirm;
    private readonly Func<DateTimeOffset> _serverNow;
    private readonly bool _canForget;
    /// <summary>2026-12-26 (аудит владельца, п. 1): кассы со старой версией (ShopDevicesApi.OutdatedKeys) — считаются при каждой загрузке.</summary>
    private HashSet<string> _outdatedKeys = new(StringComparer.Ordinal);

    private readonly Button _refresh = new() { Padding = new Thickness(16, 0) };
    private readonly TextBlock _summary = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly Border _message = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(20), IsVisible = false };
    private readonly TextBlock _messageText = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _autoRefresh = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly CancellationTokenSource _closing = new();
    private bool _loading;
    private readonly TextBlock _title = new ThemedText("NurFontTitle") { TextWrapping = TextWrapping.Wrap };
    private readonly DockPanel _root = new() { Margin = new Thickness(20, 14, 20, 16) };

    /// <summary>Последний загруженный список (для проверок).</summary>
    public IReadOnlyList<ShopDevice> Devices { get; private set; } = Array.Empty<ShopDevice>();

    /// <summary>Текст заглушки (пусто / ошибка / сервер не поддерживает); пусто — показан список.</summary>
    public string MessageText => _message.IsVisible ? _messageText.Text ?? "" : "";

    public Button RefreshButton => _refresh;

    public static string TitleText => Tr.T("Кассы магазина", "Дүкөндүн кассалары", "Shop tills", "Mağaza kasaları", "Do'kon kassalari");

    public ShopDevicesWindow() : this(null)
    {
    }

    /// <param name="load">Чем загружать список (для проверок); по умолчанию — GET company/devices/.</param>
    /// <param name="forget">Чем забывать устройство; по умолчанию — DELETE company/devices/{key}/.</param>
    /// <param name="confirm">Подтверждение «Забыть»; по умолчанию — окно-вопрос.</param>
    /// <param name="canForget">Показывать ли «Забыть» (по умолчанию — только роль «владелец»).</param>
    /// <param name="serverNow">Сейчас по часам сервера (для проверок).</param>
    public ShopDevicesWindow(Func<CancellationToken, Task<ShopDevicesResult>>? load,
        Func<string, CancellationToken, Task<bool>>? forget = null,
        Func<ShopDevice, Task<bool>>? confirm = null,
        bool? canForget = null,
        Func<DateTimeOffset>? serverNow = null,
        string? currentVersion = null)
    {
        _load = load ?? (ct => Api() is { } api ? ShopDevicesApi.LoadAsync(api, ct) : Task.FromResult(ShopDevicesResult.Of(ShopDevicesStatus.Failed)));
        _forget = forget ?? ((key, ct) => Api() is { } api ? ShopDevicesApi.ForgetAsync(api, key, ct) : Task.FromResult(false));
        _confirm = confirm ?? ConfirmForgetAsync;
        _serverNow = serverNow ?? (() => ServerClock.Correct(DateTimeOffset.UtcNow));
        _canForget = canForget ?? (Api() is { } a && ReceiptEditPolicy.IsOwnerRole(a.UserPayload));
        _ = currentVersion; // 2026-12-26: версия программы владельца больше не мерило «устарела» (см. OutdatedKeys); параметр оставлен ради совместимости вызовов

        Title = TitleText;
        Width = 900;
        Height = 620;
        MinWidth = 560;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));
        EscapeKey.Attach(this);
        Closed += (_, _) => { _closing.Cancel(); _autoRefresh.Stop(); };
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.F5 && e.KeyModifiers == Avalonia.Input.KeyModifiers.None && !e.Handled && !_loading)
            {
                e.Handled = true;
                LoadAsync().FireAndForget("Кассы магазина: F5");
            }
        };

        _refresh.Content = Tr.T("Обновить", "Жаңылоо", "Refresh", "Yenile", "Yangilash");
        _refresh.Classes.Add("sec-primary");
        _refresh.Click += async (_, _) => await LoadAsync().ConfigureAwait(true);
        _autoRefresh.Tick += (_, _) => { if (!_loading) LoadAsync().FireAndForget("Кассы магазина: автообновление"); };
        Soft(_summary);
        PanelLook(_message);
        _message.Child = _messageText;
        _messageText.Bind(TextBlock.ForegroundProperty, _messageText.GetResourceObservable("BrushText"));

        var head = new StackPanel { Spacing = 4 };
        _title.Text = TitleText;
        head.Children.Add(Strong(_title));
        head.Children.Add(Soft(new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = Tr.T("Какие кассы сейчас на связи, какая у них версия программы и кто за ними работает. Касса сообщает о себе раз в минуту.",
                "Кайсы кассалар азыр байланышта, алардагы программанын версиясы жана ким иштеп жатат. Касса өзү жөнүндө мүнөт сайын билдирет.",
                "Which tills are online now, which app version they run and who is working at them. A till reports itself once a minute.",
                "Hangi kasaların şu an çevrimiçi olduğu, hangi sürümü kullandıkları ve başında kimin çalıştığı. Kasa her dakika kendini bildirir.",
                "Qaysi kassalar hozir aloqada, ulardagi dastur versiyasi va kim ishlayapti. Kassa har daqiqada o'zi haqida xabar beradi."),
        }));

        var bar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 10) };
        _refresh.Margin = new Thickness(0, 0, 12, 6);
        _summary.Margin = new Thickness(0, 0, 0, 6);
        bar.Children.Add(_refresh);
        bar.Children.Add(_summary);

        var top = new StackPanel();
        top.Children.Add(head);
        top.Children.Add(bar);

        var body = new Grid();
        body.Children.Add(new ScrollViewer
        {
            Content = _list,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        _message.VerticalAlignment = VerticalAlignment.Top;
        body.Children.Add(_message);

        DockPanel.SetDock(top, Dock.Top);
        _root.Children.Add(top);
        _root.Children.Add(body);
        Content = _root;

        Opened += async (_, _) =>
        {
            await LoadAsync().ConfigureAwait(true);
            _autoRefresh.Start();
        };
    }

    /// <summary>Раздел программы владельца: название уже в полосе над разделом — своё прячем, поля — общие для разделов.</summary>
    public void AsOwnerSection()
    {
        _title.IsVisible = false;
        _root.Margin = OwnerSectionLayout.Margin;
    }

    private static NurMarketApiClient? Api() => App.AppHost?.Services.GetService<NurMarketApiClient>();

    // ------------------------------------------------------------------ загрузка

    /// <summary>Загрузить список заново (кнопка «Обновить», F5, раз в минуту).</summary>
    public async Task LoadAsync()
    {
        if (_loading)
            return;
        _loading = true;
        _refresh.IsEnabled = false;
        _summary.Text = Tr.T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");
        try
        {
            ShopDevicesResult result;
            try
            {
                result = await _load(_closing.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (_closing.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"«Кассы магазина»: загрузка упала ({ex.GetType().Name}).", "WARNING");
                result = ShopDevicesResult.Of(ShopDevicesStatus.Failed);
            }
            Show(result);
        }
        finally
        {
            _loading = false;
            _refresh.IsEnabled = true;
        }
    }

    private void Show(ShopDevicesResult result)
    {
        _list.Children.Clear();
        if (result.Status != ShopDevicesStatus.Ok)
        {
            // Ошибка связи — прежний список не стираем молча: показываем причину вместо него (данные могли устареть).
            Devices = Array.Empty<ShopDevice>();
            ShowMessage(result.Status switch
            {
                ShopDevicesStatus.Unsupported => Tr.T("Сервер пока не поддерживает список касс. Он появится здесь, когда NurCRM включит эту функцию, — ничего настраивать не нужно.",
                    "Сервер азырынча кассалардын тизмесин колдобойт. NurCRM бул функцияны күйгүзгөндө тизме ушул жерде пайда болот — эч нерсе жөндөөнүн кереги жок.",
                    "The server doesn't support the till list yet. It will appear here once NurCRM enables it — nothing to set up.",
                    "Sunucu kasa listesini henüz desteklemiyor. NurCRM bu özelliği açtığında liste burada görünecek — ayar gerekmez.",
                    "Server hali kassalar ro'yxatini qo'llab-quvvatlamaydi. NurCRM bu funksiyani yoqqanda ro'yxat shu yerda paydo bo'ladi — hech narsa sozlash shart emas."),
                ShopDevicesStatus.Forbidden => Tr.T("Список касс видят только владелец и администратор магазина.",
                    "Кассалардын тизмесин дүкөндүн ээси жана администратору гана көрөт.",
                    "Only the shop owner and administrator can see the till list.",
                    "Kasa listesini yalnızca mağaza sahibi ve yönetici görebilir.",
                    "Kassalar ro'yxatini faqat do'kon egasi va administratori ko'radi."),
                _ => Tr.T("Не удалось загрузить список касс: нет связи с сервером. Проверьте интернет и нажмите «Обновить».",
                    "Кассалардын тизмеси жүктөлгөн жок: сервер менен байланыш жок. Интернетти текшерип, «Жаңылоо» баскычын басыңыз.",
                    "Couldn't load the till list: no connection to the server. Check the internet and press “Refresh”.",
                    "Kasa listesi yüklenemedi: sunucuya bağlantı yok. İnterneti kontrol edip «Yenile»ye basın.",
                    "Kassalar ro'yxati yuklanmadi: server bilan aloqa yo'q. Internetni tekshirib, «Yangilash» tugmasini bosing."),
            });
            _summary.Text = "";
            return;
        }

        Devices = result.Devices;
        if (Devices.Count == 0)
        {
            ShowMessage(Tr.T("Пока ни одна касса не сообщила о себе. Касса появится здесь через минуту после входа в NurCRM (нужна версия кассы с этой функцией — обновите кассы).",
                "Азырынча бир да касса өзү жөнүндө билдире элек. Касса NurCRMге киргенден бир мүнөттөн кийин бул жерде пайда болот (ушул функциясы бар версия керек — кассаларды жаңыртыңыз).",
                "No till has reported yet. A till appears here a minute after it signs in to NurCRM (it needs an app version with this feature — update the tills).",
                "Henüz hiçbir kasa kendini bildirmedi. Kasa NurCRM'e girişten bir dakika sonra burada görünür (bu özelliğe sahip sürüm gerekir — kasaları güncelleyin).",
                "Hozircha birorta kassa o'zi haqida xabar bermadi. Kassa NurCRM'ga kirgandan bir daqiqa o'tib shu yerda paydo bo'ladi (shu funksiyali versiya kerak — kassalarni yangilang)."));
            _summary.Text = "";
            return;
        }

        _message.IsVisible = false;
        var now = _serverNow();
        // 2026-12-26 (аудит владельца, п. 1): «устарела» — ниже самой новой версии среди касс того же типа, бывших на связи за 7 дней
        // (по часам сервера), а не ниже версии программы владельца.
        _outdatedKeys = ShopDevicesApi.OutdatedKeys(Devices, now);
        foreach (var d in Devices)
            _list.Children.Add(Card(d, now));
        var online = Devices.Count(d => d.Online);
        var outdated = _outdatedKeys.Count;
        var text = Tr.T($"На связи: {online} из {Devices.Count}", $"Байланышта: {Devices.Count} ичинен {online}", $"Online: {online} of {Devices.Count}",
            $"Çevrimiçi: {Devices.Count} kasadan {online}", $"Aloqada: {Devices.Count} tadan {online} ta");
        if (outdated > 0)
            text += " · " + Tr.T($"устарели: {outdated}", $"эскиргендер: {outdated}", $"outdated: {outdated}", $"eski: {outdated}", $"eskirgan: {outdated}");
        _summary.Text = text;
    }

    private void ShowMessage(string text)
    {
        _messageText.Text = text;
        _message.IsVisible = true;
    }

    // ------------------------------------------------------------------ карточка

    private Control Card(ShopDevice d, DateTimeOffset now)
    {
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10) };
        PanelLook(card);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var left = new StackPanel { Spacing = 4 };
        var name = string.IsNullOrWhiteSpace(d.Name) ? Tr.T("Без имени", "Аты жок", "No name", "Adsız", "Nomsiz") : d.Name;
        left.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = name, TextWrapping = TextWrapping.Wrap }));

        var meta = new List<string>();
        if (d.CashboxName.Length > 0)
            meta.Add(Tr.T("Касса", "Касса", "Till", "Kasa", "Kassa") + ": " + d.CashboxName);
        if (d.User.Length > 0)
            meta.Add(Tr.T("Сотрудник", "Кызматкер", "Employee", "Çalışan", "Xodim") + ": " + d.User);
        if (meta.Count > 0)
            left.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = string.Join(" · ", meta), TextWrapping = TextWrapping.Wrap }));

        // Версия и связь — в одну строку, на узком окне переносятся.
        var line = new WrapPanel { Orientation = Orientation.Horizontal };
        var version = d.AppVersion.Length > 0 ? d.AppVersion : "—";
        line.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = Tr.T("Версия", "Версия", "Version", "Sürüm", "Versiya") + " " + version, Margin = new Thickness(0, 0, 10, 2), VerticalAlignment = VerticalAlignment.Center }));
        if (_outdatedKeys.Contains(d.Key))
            line.Children.Add(Pill(Tr.T("устарела, обновите", "эскирген, жаңыртыңыз", "outdated, please update", "eski, güncelleyin", "eskirgan, yangilang"), "BrushWarningSoft", "BrushWarning"));
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 10, 2), VerticalAlignment = VerticalAlignment.Center };
        var dot = new Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
        dot.Bind(Shape.FillProperty, dot.GetResourceObservable(d.Online ? "BrushSuccess" : "BrushTextSoft"));
        var statusText = new ThemedText("NurFontCaption") { Text = ShopDevicesApi.StatusText(d, now), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        statusText.Bind(TextBlock.ForegroundProperty, statusText.GetResourceObservable(d.Online ? "BrushSuccess" : "BrushTextSoft"));
        if (d.Online)
            statusText.FontWeight = FontWeight.SemiBold;
        status.Children.Add(dot);
        status.Children.Add(statusText);
        line.Children.Add(status);
        left.Children.Add(line);
        grid.Children.Add(left);

        if (_canForget)
        {
            var forget = new Button
            {
                Content = Tr.T("Забыть", "Унутуу", "Forget", "Unut", "Unutish"),
                Padding = new Thickness(14, 0),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = d.Key,
            };
            forget.Classes.Add("sec-outline");
            Avalonia.Automation.AutomationProperties.SetName(forget, Tr.T("Забыть устройство", "Түзмөктү унутуу", "Forget device", "Cihazı unut", "Qurilmani unutish") + " " + name);
            forget.Click += async (_, _) => await ForgetAsync(d, forget).ConfigureAwait(true);
            Grid.SetColumn(forget, 1);
            grid.Children.Add(forget);
        }

        card.Child = grid;
        return card;
    }

    private static Border Pill(string text, string background, string foreground)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(foreground));
        var b = new Border { Child = t, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 1), Margin = new Thickness(0, 0, 10, 2), VerticalAlignment = VerticalAlignment.Center };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable(background));
        return b;
    }

    // ------------------------------------------------------------------ «Забыть»

    private async Task ForgetAsync(ShopDevice d, Button button)
    {
        if (!await _confirm(d).ConfigureAwait(true))
            return;
        button.IsEnabled = false;
        bool ok;
        try
        {
            ok = await _forget(d.Key, _closing.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Кассы магазина»: «Забыть» упало ({ex.GetType().Name}).", "WARNING");
            ok = false;
        }
        if (!ok)
        {
            button.IsEnabled = true;
            _summary.Text = Tr.T("Не удалось забыть устройство: нет связи или сервер отказал. Попробуйте ещё раз.",
                "Түзмөк унутулган жок: байланыш жок же сервер баш тартты. Кайра аракет кылыңыз.",
                "Couldn't forget the device: no connection or the server refused. Try again.",
                "Cihaz unutulamadı: bağlantı yok veya sunucu reddetti. Tekrar deneyin.",
                "Qurilma unutilmadi: aloqa yo'q yoki server rad etdi. Qayta urinib ko'ring.");
            return;
        }
        await LoadAsync().ConfigureAwait(true);
    }

    private Task<bool> ConfirmForgetAsync(ShopDevice d)
    {
        var name = string.IsNullOrWhiteSpace(d.Name) ? d.Key : d.Name;
        return PosDialogs.ConfirmYesNoModalAsync(this,
            Tr.T($"Убрать «{name}» из списка касс? Если касса снова войдёт в NurCRM, она появится в списке сама.",
                $"«{name}» кассалардын тизмесинен алынсынбы? Касса кайра NurCRMге кирсе, тизмеде өзү пайда болот.",
                $"Remove “{name}” from the till list? If the till signs in to NurCRM again, it will reappear by itself.",
                $"«{name}» kasa listesinden kaldırılsın mı? Kasa NurCRM'e tekrar girerse listede kendiliğinden görünür.",
                $"«{name}» kassalar ro'yxatidan olib tashlansinmi? Kassa NurCRM'ga yana kirsa, ro'yxatda o'zi paydo bo'ladi."),
            Tr.T("Забыть устройство", "Түзмөктү унутуу", "Forget device", "Cihazı unut", "Qurilmani unutish"),
            confirmText: Tr.T("Забыть", "Унутуу", "Forget", "Unut", "Unutish"),
            cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
            danger: true, enterCancels: true);
    }

    // ------------------------------------------------------------------ вид

    private static T Soft<T>(T c) where T : TextBlock
    {
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable("BrushTextSoft"));
        return c;
    }

    private static T Strong<T>(T c) where T : TextBlock
    {
        c.FontWeight = FontWeight.Bold;
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable("BrushText"));
        return c;
    }

    private static void PanelLook(Border b)
    {
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("BrushPanel"));
        b.Bind(Border.BorderBrushProperty, b.GetResourceObservable("BrushBorder"));
    }
}
