using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-17 («Ваша касса устарела», ответ Умара 17.12): ненавязчивая полоса «Вышла новая версия X. Обновите кассу» в окне кассира и в программе владельца.
/// Это полоса в разметке окна (как PhoneRequestBanner), а не окно поверх: продажи не закрывает и фокус у сканера не забирает. «Обновить» запускает обычное обновление (<see cref="AutoUpdateUi"/>);
/// где автообновления нет (Linux-архив, Android) — только текст «скачайте с сайта nurcrm.kg». «×» прячет на 24 ч. Сервер ничего не прислал / версия не новее / связи нет — полосы нет.
/// Версию берёт <see cref="ClientVersions"/>: из capabilities, а если оттуда не пришла — отдельным запросом при запуске и раз в 6 ч.</summary>
public sealed class ClientVersionBanner : Border
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(12);

    private readonly ThemedText _message = new("NurFontBody") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private DispatcherTimer? _timer;

    public Button UpdateButton { get; }
    public Button CloseButton { get; }
    public string MessageText => _message.Text ?? "";

    /// <summary>Кнопка отпустила клавиатуру — окно возвращает фокус сканеру.</summary>
    public event Action? Released;

    /// <summary>Нажали «Обновить» (для проверки в тестах; в окне запускает обновление).</summary>
    public Action<ClientVersionBanner>? UpdateAction { get; set; }

    /// <summary>Только для тестов: принудительно «автообновление есть / нет» (в тестах Velopack не установлен).</summary>
    public bool? CanUpdateForTests { get; set; }

    public ClientVersionBanner()
    {
        IsVisible = false;
        Padding = new Thickness(14, 6);
        BorderThickness = new Thickness(0, 1, 0, 1);
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushAccentSoft"));
        this.Bind(BorderBrushProperty, this.GetResourceObservable("BrushBorder"));
        _message.Bind(TextBlock.ForegroundProperty, _message.GetResourceObservable("BrushText"));

        UpdateButton = Make(Tr.T("Обновить", "Жаңыртуу", "Update", "Güncelle", "Yangilash"), "sec-primary", 110);
        CloseButton = Make("×", "sec-outline", 40);
        CloseButton.MinWidth = 40;
        ToolTip.SetTip(CloseButton, Tr.T("Скрыть на сутки", "Бир күнгө жашыруу", "Hide for a day", "Bir günlüğüne gizle", "Bir kunga yashirish"));
        UpdateButton.Click += (_, _) => OnUpdate();
        CloseButton.Click += (_, _) =>
        {
            ClientVersions.Dismiss();
            Released?.Invoke();
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { UpdateButton, CloseButton } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(actions, 1);
        grid.Children.Add(_message);
        grid.Children.Add(actions);
        Child = grid;

        AttachedToVisualTree += (_, _) => Start();
        DetachedFromVisualTree += (_, _) => Stop();
    }

    private static Button Make(string text, string cls, double minWidth)
    {
        var b = new Button { Content = text, MinHeight = 40, MinWidth = minWidth, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false };
        b.Classes.Add(cls);
        return b;
    }

    private void Start()
    {
        if (_timer is not null)
            return;
        ClientVersions.Changed += OnChanged;
        _timer = new DispatcherTimer { Interval = ClientVersions.CheckEvery };
        _timer.Tick += (_, _) => _ = CheckAsync();
        _timer.Start();
        var timer = _timer;
        DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(_timer, timer))
                _ = CheckAsync();
        }, FirstCheck);
        Refresh();
    }

    private void Stop()
    {
        ClientVersions.Changed -= OnChanged;
        _timer?.Stop();
        _timer = null;
    }

    // Changed приходит из потока запроса — переходим в поток интерфейса.
    private void OnChanged() => Dispatcher.UIThread.Post(Refresh);

    /// <summary>Спросить сервер (если capabilities версию не принесли) и обновить полосу. Ошибки — тихо.</summary>
    public async System.Threading.Tasks.Task CheckAsync()
    {
        try
        {
            if (App.AppHost?.Services.GetService<NurMarketApiClient>() is { } api)
                await ClientVersions.RefreshAsync(api).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Плашка «новая версия»: {ex.GetType().Name}", "DEBUG");
        }
        Refresh();
    }

    /// <summary>Показать или спрятать полосу по текущему состоянию <see cref="ClientVersions"/>.</summary>
    public void Refresh()
    {
        var version = ClientVersions.VersionToShow();
        if (version is null)
        {
            IsVisible = false;
            return;
        }
        var canUpdate = CanUpdateForTests ?? CanUpdateInPlace();
        UpdateButton.IsVisible = canUpdate;
        _message.Text = canUpdate
            ? (AppMode.IsOwner
                ? Tr.T($"Вышла новая версия {version}. Обновите программу.", $"{version} жаңы версиясы чыкты. Программаны жаңыртыңыз.", $"Version {version} is out. Please update the program.",
                    $"{version} sürümü çıktı. Lütfen programı güncelleyin.", $"{version} yangi versiyasi chiqdi. Dasturni yangilang.")
                : Tr.T($"Вышла новая версия {version}. Обновите кассу.", $"{version} жаңы версиясы чыкты. Кассаны жаңыртыңыз.", $"Version {version} is out. Please update the till.",
                    $"{version} sürümü çıktı. Lütfen kasayı güncelleyin.", $"{version} yangi versiyasi chiqdi. Kassani yangilang."))
            : Tr.T($"Вышла новая версия {version}. Скачайте её с сайта nurcrm.kg.", $"{version} жаңы версиясы чыкты. nurcrm.kg сайтынан жүктөп алыңыз.",
                $"Version {version} is out. Download it from nurcrm.kg.", $"{version} sürümü çıktı. nurcrm.kg sitesinden indirin.", $"{version} yangi versiyasi chiqdi. Uni nurcrm.kg saytidan yuklab oling.");
        IsVisible = true;
    }

    /// <summary>Автообновление работает (установленная Windows-версия): есть кнопка «Обновить». Иначе — текст про сайт.</summary>
    internal static bool CanUpdateInPlace() =>
        App.AppHost?.Services.GetService<AutoUpdateCoordinator>() is { Supported: true };

    private void OnUpdate()
    {
        try
        {
            if (UpdateAction is { } test)
            {
                test(this);
                return;
            }
            if (TopLevel.GetTopLevel(this) is Window owner)
                AutoUpdateUi.HandleBadgeClick(owner, _ => { });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Плашка «новая версия»: обновление не запущено: {ex.Message}", "WARNING");
        }
        finally
        {
            Released?.Invoke();
        }
    }
}
