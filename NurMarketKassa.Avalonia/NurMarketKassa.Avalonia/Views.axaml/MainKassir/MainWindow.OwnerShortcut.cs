using Avalonia.Controls;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>2026-12-04 (этап 3 «касса и программа владельца вместе»): ярлык программы владельца по тарифу (<see cref="OwnerShortcutPrompt"/>).</summary>
public partial class MainWindow
{
    private readonly OwnerShortcutPrompt _ownerShortcuts = new();
    private DispatcherTimer? _ownerShortcutTimer;

    private void StartOwnerShortcutWatch()
    {
        // 2026-12-10: на Android тоже — значок программы владельца по тарифу (OwnerIconHost)
        if (AppMode.IsOwner || (OperatingSystem.IsAndroid() && OwnerShortcuts.IconPlatform is null) || _ownerShortcutTimer is not null)
            return;
        // раз в 20 с: тариф может прийти после открытия кассы или смениться на сервере; первый раз — после стартовых окон
        _ownerShortcutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _ownerShortcutTimer.Tick += (_, _) => _ = _ownerShortcuts.TickAsync(this, OwnerShortcutBusy);
        _ownerShortcutTimer.Start();
        DispatcherTimer.RunOnce(() =>
        {
            if (!_windowDisposed)
                _ = _ownerShortcuts.TickAsync(this, OwnerShortcutBusy);
        }, TimeSpan.FromSeconds(8));
    }

    /// <summary>Кассира не прерываем: чек с товарами, оплата, открыто другое окно, ввод в поле.</summary>
    private bool OwnerShortcutBusy() =>
        _windowDisposed || !IsVisible || WindowState == WindowState.Minimized
        || _viewModel.Basket.HasItems || _viewModel.Basket.IsBusy
        || OwnedWindows.Any(w => w.IsVisible)
        || ModalAnnouncements.ImportantShowing || ModalAnnouncements.BackgroundOpen || SessionExpiryMonitor.IsExpired
        || SessionExpiredPrompt.IsUserBusy(this);
}
