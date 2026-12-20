using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-05 (задача бэкенда): плашка «укажите номер телефона» в кассе и программе владельца. Это полоса в разметке окна, а не окно поверх:
/// продажу не закрывает и фокус у сканера не забирает (поле получает фокус только по щелчку; Enter — в том числе от сканера — номер не отправляет,
/// а возвращает фокус окну). Висит, пока не нажаты «Сделано» или «Убрать» (или напоминание не убрали на сайте). Кассирам и без связи не показывается.</summary>
public sealed class PhoneRequestBanner : Border
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(10);

    private readonly TextBlock _title = new ThemedText("NurFontBody") { FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private IReadOnlyList<PhoneRequestNotices.Notice> _notices = Array.Empty<PhoneRequestNotices.Notice>();
    private DispatcherTimer? _timer;
    private bool _busy;

    public TextBox PhoneBox { get; } = new() { Watermark = "+996 700 123 456", MaxLength = 32, Width = 210, MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center };
    public Button DoneButton { get; }
    public Button RemoveButton { get; }
    public string TitleText => _title.Text ?? "";
    public string MessageText => _message.Text ?? "";
    public string ErrorText => _error.IsVisible ? _error.Text ?? "" : "";

    /// <summary>Плашка отпустила клавиатуру (кнопка или Enter в поле) — окно возвращает фокус сканеру.</summary>
    public event Action? Released;

    public PhoneRequestBanner()
    {
        IsVisible = false;
        Padding = new Thickness(14, 8);
        BorderThickness = new Thickness(0, 1, 0, 1);
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWarningSoft"));
        this.Bind(BorderBrushProperty, this.GetResourceObservable("BrushWarning"));
        foreach (var text in new[] { _title, _message })
            text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("BrushText"));
        _error.Bind(TextBlock.ForegroundProperty, _error.GetResourceObservable("BrushDanger"));

        DoneButton = Make(Tr.T("Сделано", "Даяр", "Done", "Tamam", "Bajarildi"), "sec-primary");
        RemoveButton = Make(Tr.T("Убрать", "Алып салуу", "Dismiss", "Kaldır", "Olib tashlash"), "sec-outline");
        DoneButton.Click += async (_, _) => await DoneAsync().ConfigureAwait(true);
        RemoveButton.Click += async (_, _) => await RemoveAsync().ConfigureAwait(true);
        PhoneBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            Released?.Invoke();
        };

        var controls = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in new Control[] { PhoneBox, DoneButton, RemoveButton })
        {
            c.Margin = new Thickness(0, 4, 8, 0);
            controls.Children.Add(c);
        }
        Child = new StackPanel { Spacing = 2, Children = { _title, _message, controls, _error } };

        DetachedFromVisualTree += (_, _) => Stop();
    }

    private static Button Make(string text, string cls)
    {
        var b = new Button { Content = text, MinHeight = 40, MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        b.Classes.Add(cls);
        return b;
    }

    public void Start()
    {
        if (_timer is not null)
            return;
        _timer = new DispatcherTimer { Interval = CheckEvery };
        _timer.Tick += (_, _) => _ = CheckAsync();
        _timer.Start();
        var timer = _timer;
        DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(_timer, timer))
                _ = CheckAsync();
        }, FirstCheck);
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
    }

    public async Task CheckAsync()
    {
        try
        {
            if (_busy)
                return;
            if (!Allowed() || Api() is not { } api)
            {
                Hide();
                return;
            }
            var list = await PhoneRequestNotices.LoadAsync(api).ConfigureAwait(true);
            if (list is null || _busy)
                return; // без связи — тихо: что показано, то и остаётся
            if (list.Count == 0 || !Allowed())
            {
                Hide();
                return;
            }
            _notices = list;
            var first = list[0];
            _title.Text = first.Title.Length > 0 ? first.Title : Tr.T("Укажите номер телефона", "Телефон номериңизди көрсөтүңүз", "Add your phone number", "Telefon numaranızı girin", "Telefon raqamingizni kiriting");
            _message.Text = first.Message;
            _message.IsVisible = first.Message.Length > 0;
            IsVisible = true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Напоминание о телефоне: {ex.GetType().Name}", "DEBUG");
        }
    }

    internal async Task DoneAsync()
    {
        if (_busy || Api() is not { } api)
            return;
        if (!PhoneRequestNotices.TryNormalize(PhoneBox.Text, out var phone))
        {
            ShowError(PhoneRequestNotices.PhoneError);
            return;
        }
        await Busy(async () =>
        {
            try
            {
                await PhoneRequestNotices.SavePhoneAsync(api, phone).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Телефон в профиле не сохранён: {ex.GetType().Name}", "WARNING");
                var reason = ex is ApiException { StatusCode: >= 400 and < 500 } api4
                    ? api4.Message
                    : Tr.T("Нет связи с сервером.", "Сервер менен байланыш жок.", "No connection to the server.", "Sunucuyla bağlantı yok.", "Server bilan aloqa yo'q.");
                ShowError(Tr.T("Номер не сохранён. ", "Номер сакталган жок. ", "The number was not saved. ", "Numara kaydedilmedi. ", "Raqam saqlanmadi. ") + reason);
                return;
            }
            if (await PhoneRequestNotices.DeleteAsync(api, _notices).ConfigureAwait(true))
                Finish();
            else
                ShowError(Tr.T("Номер сохранён, но напоминание убрать не удалось — нажмите «Убрать» позже.",
                    "Номер сакталды, бирок эскертүү алынган жок — кийинчерээк «Алып салуу» басыңыз.",
                    "The number is saved, but the reminder could not be removed — press “Dismiss” later.",
                    "Numara kaydedildi ama hatırlatma kaldırılamadı — sonra «Kaldır»a basın.",
                    "Raqam saqlandi, lekin eslatma olib tashlanmadi — keyinroq «Olib tashlash»ni bosing."));
        }).ConfigureAwait(true);
    }

    internal async Task RemoveAsync()
    {
        if (_busy || Api() is not { } api)
            return;
        await Busy(async () =>
        {
            if (await PhoneRequestNotices.DeleteAsync(api, _notices).ConfigureAwait(true))
                Finish();
            else
                ShowError(Tr.T("Не получилось убрать напоминание — проверьте связь и попробуйте ещё раз.",
                    "Эскертүүнү алуу мүмкүн болгон жок — байланышты текшерип, кайра аракет кылыңыз.",
                    "Could not remove the reminder — check the connection and try again.",
                    "Hatırlatma kaldırılamadı — bağlantıyı kontrol edip tekrar deneyin.",
                    "Eslatmani olib tashlab bo'lmadi — aloqani tekshirib, qayta urinib ko'ring."));
        }).ConfigureAwait(true);
    }

    private async Task Busy(Func<Task> work)
    {
        _busy = true;
        DoneButton.IsEnabled = RemoveButton.IsEnabled = false;
        _error.IsVisible = false;
        try { await work().ConfigureAwait(true); }
        finally
        {
            _busy = false;
            DoneButton.IsEnabled = RemoveButton.IsEnabled = true;
            Released?.Invoke();
        }
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.IsVisible = true;
    }

    private void Finish()
    {
        PhoneBox.Text = "";
        Hide();
    }

    private void Hide()
    {
        IsVisible = false;
        _error.IsVisible = false;
        _notices = Array.Empty<PhoneRequestNotices.Notice>();
    }

    private static bool Allowed()
    {
        var services = App.AppHost?.Services;
        return services?.GetService<IAuthApiService>() is { } auth
               && PhoneRequestNotices.RoleAllows(auth.UserPayload, services.GetService<IAutonomousAuthService>()?.IsCurrentSessionAutonomous == true);
    }

    private static NurMarketApiClient? Api() => App.AppHost?.Services.GetService<NurMarketApiClient>();
}
