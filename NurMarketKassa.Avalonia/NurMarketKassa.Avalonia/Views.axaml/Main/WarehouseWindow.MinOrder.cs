using Avalonia;
using Avalonia.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 2): кнопка «Ниже минимума (N)» в строке фильтров «Склада» — окно «Ниже минимума — заказать» (заказ поставщикам по
/// «Минимальному остатку» карточки). Видна, только когда такие товары есть (и когда «Закупки» не скрыты тарифом), поэтому у магазинов без минимумов склад выглядит как раньше.</summary>
public partial class WarehouseWindow
{
    private Button? _minOrderButton;

    private void AddMinOrderButton()
    {
        if (_minOrderButton is not null)
            return;
        var button = SectionCards.Secondary("");
        button.Name = "WarehouseMinOrderButton";
        button.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        button.Padding = new Thickness(16, 0);
        button.Margin = new Thickness(0, 0, 12, 6);
        button.IsVisible = false;
        ToolTip.SetTip(button, T("Товары, у которых остаток ниже «Минимального остатка» карточки: заказ поставщикам по минимуму",
            "Калдыгы карточкадагы «Минималдуу калдыктан» төмөн товарлар: минимум боюнча жеткирүүчүлөргө буйрутма",
            "Products whose stock is below the card's “Minimum stock”: order from suppliers up to the minimum",
            "Stoğu kartın «Asgari stok»unun altında olan ürünler: asgariye kadar tedarikçilere sipariş",
            "Qoldig'i kartadagi «Minimal qoldiq»dan past mahsulotlar: minimumgacha yetkazib beruvchilarga buyurtma"));
        button.Click += async (_, _) =>
        {
            try
            {
                await MinStockOrderDialog.OpenAsync(this).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Склад: окно «Ниже минимума — заказать» не открылось: {ex}", "WARNING");
            }
        };
        _minOrderButton = button;
        WarehouseFiltersRow.Children.Insert(Math.Min(1, WarehouseFiltersRow.Children.Count), button);
        RefreshMinOrderButton();
        Action refresh = () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshMinOrderButton);
        CatalogCacheService.CacheUpdated += refresh;
        Closed += (_, _) => CatalogCacheService.CacheUpdated -= refresh;
    }

    private void RefreshMinOrderButton()
    {
        if (_minOrderButton is not { } button)
            return;
        var count = !TariffGate.CanUsePurchasing ? 0 : // 2026-12-26 (Б3): и купленный модуль «Закупки»
            CatalogCacheService.Products.Count(t => !t.IsService && MinStockOrder.IsBelow(t.Quantity, t.MinQuantity ?? 0));
        button.IsVisible = count > 0;
        var text = T($"Ниже минимума ({count})", $"Минимумдан төмөн ({count})", $"Below minimum ({count})", $"Minimum altı ({count})", $"Minimumdan past ({count})");
        button.Content = text;
        Avalonia.Automation.AutomationProperties.SetName(button, T("Ниже минимума — заказать поставщикам", "Минимумдан төмөн — жеткирүүчүлөргө буйрутма берүү", "Below minimum — order from suppliers", "Minimum altı — tedarikçilere sipariş ver", "Minimumdan past — yetkazib beruvchilarga buyurtma berish") + $" ({count})");
    }
}
