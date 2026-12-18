using Avalonia.Controls;

namespace NurMarketKassa.AvaloniaHost.Views.Main.Controls;

public partial class MainStatusBarView : UserControl
{
    public MainStatusBarView()
    {
        InitializeComponent();
        // 2026-10-25, ТЗ «оприходование в фоне» (Q5): значок «в фоне: N» после значка очереди продаж (скрыт, пока приходов в фоне нет).
        if (Content is StackPanel bar && BackgroundReceiptsBadge.Create() is { } badge)
            bar.Children.Insert(Math.Min(3, bar.Children.Count), badge);
    }

    /// <summary>2026-12-17 (жалоба владельца): нажатие на отсчёт «Касса закроется через …» сразу ведёт к оплате тарифа (кассиру без прав — «Попросите владельца оплатить тариф»).</summary>
    private void OnSubscriptionBadge_PointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;
        NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Open(TopLevel.GetTopLevel(this) as Window);
    }
}
