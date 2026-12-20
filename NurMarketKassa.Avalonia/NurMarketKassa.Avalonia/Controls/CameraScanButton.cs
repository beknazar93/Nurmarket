using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Controls;

/// <summary>2026-12-13 (владелец: «кнопка „Сканировать камерой“ должна быть везде, где используется сканер штрихкодов»): единая кнопка-значок камеры рядом с полем скана или поиска.
/// Один путь, без своей логики окон: код с камеры уходит туда же, куда ушёл бы скан ручного сканера в этом окне —
/// (а) <see cref="Target"/> не задан: как скан USB-сканера (<see cref="CameraScan.InjectAsScan"/> → событие сканера, его ловит окно чека, склада или карточки товара);
/// (б) <see cref="Target"/> задан (окно с полем ввода без общего обработчика): код вписывается в поле и нажимается Enter — то же, что делает сканер-клавиатура.
/// <see cref="Continuous"/> — «сканировать подряд» (массовая приёмка): окно камеры не закрывается, каждый код уходит в окно, закрывает кассир.
/// Видимость — CameraScanUi (сканер камеры установлен и настройка «Камера как сканер» не «Никогда»). Если в кассе (не в программе владельца) включён «Телефон как сканер»,
/// нажатие открывает короткое меню: «Камера этого компьютера» / «Телефон как сканер (QR для подключения)».</summary>
public sealed class CameraScanButton : Button
{
    /// <summary>Поле ввода, куда вписывается код (null — код уходит как скан сканера).</summary>
    public TextBox? Target { get; set; }

    /// <summary>Режим «подряд» (окно камеры остаётся открытым, пока кассир не нажмёт «Готово»).</summary>
    public bool Continuous { get; set; }

    /// <summary>Для проверок: подменить приём кода (иначе — поле или скан).</summary>
    public Action<string>? SinkOverride { get; set; }

    /// <summary>Что включить на время сеанса камеры (вернуть — Dispose): например, в «Приёмке» на время «подряд» не спрашивать количество при повторном скане (вопрос оказался бы под окном камеры).</summary>
    public Func<IDisposable?>? Session { get; set; }

    /// <summary>2026-12-13 (живая проверка): стиль класса «mdl2» подключён не во всех окнах (склад, диалоги его не включают) — там значок камеры рисовался пустым квадратом. Шрифт задаём прямо на значке.</summary>
    private static readonly Avalonia.Media.FontFamily IconFont = new("Segoe MDL2 Assets, Segoe UI Symbol, sans-serif");

    protected override Type StyleKeyOverride => typeof(Button);

    public static string Title => Tr.T("Сканировать камерой", "Камера менен сканерлөө", "Scan with the camera", "Kamerayla tara", "Kamera bilan skanerlash");

    public static string ContinuousTitle => Tr.T("Сканировать подряд (камера не закрывается)", "Удаа-удаа сканерлөө (камера жабылбайт)", "Scan one after another (the camera stays open)", "Art arda tara (kamera açık kalır)", "Ketma-ket skanerlash (kamera yopilmaydi)");

    public CameraScanButton(TextBox? target = null, bool continuous = false, double size = 44)
    {
        Target = target;
        Continuous = continuous;
        Classes.Add("SecondaryButton");
        Width = size;
        MinHeight = size;
        Height = size;
        Padding = new Thickness(0);
        Focusable = false; // Enter сканера не должен нажимать кнопку (как у остальных кнопок чека)
        VerticalAlignment = VerticalAlignment.Center;
        Content = new TextBlock { Classes = { "mdl2" }, FontFamily = IconFont, Text = "", FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var title = continuous ? ContinuousTitle : Title;
        if (continuous)
        {
            // Камера и «+»: «много кодов подряд» — шире обычной кнопки.
            Width = double.NaN;
            MinWidth = size;
            Padding = new Thickness(8, 0);
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children =
            {
                new TextBlock { Classes = { "mdl2" }, FontFamily = IconFont, Text = "\uE722", FontSize = 18, VerticalAlignment = VerticalAlignment.Center },
                new ThemedText("NurFontSubtitle") { Text = "+", FontWeight = Avalonia.Media.FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center },
            } };
        }
        ToolTip.SetTip(this, title);
        Avalonia.Automation.AutomationProperties.SetName(this, title);
        Avalonia.Automation.AutomationProperties.SetAutomationId(this, "camera-scan-button");
        Bind(IsVisibleProperty, new Binding(nameof(CameraScanUi.IsVisible)) { Source = CameraScanUi.Instance });
        Click += OnClick;
    }

    private async void OnClick(object? sender, RoutedEventArgs e)
    {
        if (PhoneMenuApplies())
        {
            ShowMenu(this, RunCameraAsync);
            return;
        }
        await RunCameraAsync().ConfigureAwait(true);
    }

    /// <summary>Меню «камера / телефон» — только в кассе на Windows и только когда «Телефон как сканер» включён.
    /// 2026-12-13 (аудит К-1): ещё и когда тариф/модуль открывает телефон-сканер (<see cref="PhoneLinkHost.ScannerAllowed"/>): без «Касса Плюс» скан с телефона получает отказ, пункта в меню быть не должно.</summary>
    private static bool PhoneMenuApplies() => !AppMode.IsOwner && OperatingSystem.IsWindows() && PhoneLinkHost.ScannerAllowed && PhoneLinkHost.IsListening;

    /// <summary>Нажатие кнопки камеры в окнах, где код уходит как скан сканера (чек, карточка товара, склад): меню или сразу камера.</summary>
    public static async Task ClickAsScanAsync(Control anchor)
    {
        if (PhoneMenuApplies())
            ShowMenu(anchor, CameraScan.ScanIntoKassaAsync);
        else
            await CameraScan.ScanIntoKassaAsync().ConfigureAwait(true);
    }

    /// <summary>Открыть камеру и отдать код(ы) окну.</summary>
    public async Task RunCameraAsync()
    {
        Action<string> sink = SinkOverride ?? Accept;
        using var session = Session?.Invoke();
        if (Continuous)
            await CameraScan.ScanManyAsync(sink).ConfigureAwait(true);
        else if (await CameraScan.ScanCodeAsync().ConfigureAwait(true) is { } code)
            sink(code);
    }

    private void Accept(string code)
    {
        PosLogger.Log($"Камера-сканер: код ({code.Length} симв.) → {(Target is null ? "скан" : "поле")}.", "CART");
        if (Target is null)
        {
            CameraScan.InjectAsScan(code);
            return;
        }
        Target.Text = code;
        Target.CaretIndex = code.Length;
        Target.Focus();
        // Как сканер-клавиатура: цифры в поле и Enter — все обработчики окна работают прежним путём.
        Target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = Target });
    }

    private static void ShowMenu(Control anchor, Func<Task> runCamera)
    {
        var camera = new MenuItem { Header = Tr.T("Камера этого компьютера", "Бул компьютердин камерасы", "This computer's camera", "Bu bilgisayarın kamerası", "Bu kompyuterning kamerasi") };
        camera.Click += async (_, _) => await runCamera().ConfigureAwait(true);
        var phone = new MenuItem { Header = Tr.T("Телефон как сканер (QR для подключения)", "Телефон сканер катары (туташуу үчүн QR)", "Phone as a scanner (QR to connect)", "Telefon tarayıcı olarak (bağlanmak için QR)", "Telefon skaner sifatida (ulanish uchun QR)") };
        if (!PhoneLinkHost.CanManage())
        {
            phone.IsEnabled = false;
            phone.Header = Tr.T("Телефон как сканер — подключает владелец или администратор", "Телефон сканер катары — ээси же администратор туташтырат", "Phone as a scanner — the owner or an administrator connects it",
                "Telefon tarayıcı olarak — sahip veya yönetici bağlar", "Telefon skaner sifatida — egasi yoki administrator ulaydi");
        }
        else
            phone.Click += async (_, _) =>
            {
                var window = new PhoneLinkPairWindow();
                if (TopLevel.GetTopLevel(anchor) is Window owner)
                    await window.ShowDialog(owner).ConfigureAwait(true);
                else
                    window.Show();
            };
        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight, Items = { camera, phone } };
        flyout.ShowAt(anchor);
    }
}
