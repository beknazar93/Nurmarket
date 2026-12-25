using Avalonia;
using Avalonia.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-25 (сравнение с UMAG, волна 2, п. 2: «настройка колонок»): «Колонки ▾» у таблицы товаров «Склада» — тот же общий механизм, что в «Приходах»
/// (<see cref="OwnerColumnsMenu"/>, owner-columns.json). Прятать можно «Код / штрихкод», «Цена», «Себестоимость» (если её вообще видно по правам) и «Остаток»;
/// название и действия — всегда. Выбор владельца складывается с правилами окна: узкая таблица прячет код, слепая ревизия — остаток, нет права — себестоимость.</summary>
public partial class WarehouseWindow
{
    public const string ProductsColumnsKey = "warehouse.products";
    private Button? _productsColumnsButton;

    /// <summary>Кнопка «Колонки ▾» (для проверок).</summary>
    public Button? ProductsColumnsButton => _productsColumnsButton;

    private void InitProductsColumnsButton()
    {
        if (WarehouseFiltersRow is null || _productsColumnsButton is not null)
            return;
        var button = OwnerColumnsMenu.Create(this, "ProductsColumns",
            Tr.T("Выбрать колонки списка товаров", "Товарлар тизмесинин мамычаларын тандоо", "Choose the product list columns",
                "Ürün listesinin sütunlarını seç", "Mahsulotlar ro'yxati ustunlarini tanlash"),
            () => ProductsColumnsKey,
            HideableProductColumns,
            () =>
            {
                ApplyProductColumns();
                FitProductsGrid(ProductsGrid.Bounds.Width); // 2026-12-26: узость пересчитывается по видимым колонкам
            },
            // 2026-12-26 (аудит владельца): в узкой таблице «Код / штрихкод» прячется сам — его галочка недоступна, с причиной.
            key => key == "CodeDisplay" && ProductsGrid.Classes.Contains("row-compact") ? OwnerColumnsMenu.NoRoomText : null);
        button.Margin = new Thickness(0, 0, 0, 6);
        button.IsVisible = ViewTilesRadio.IsChecked != true;
        ViewListRadio.IsCheckedChanged += (_, _) => button.IsVisible = ViewTilesRadio.IsChecked != true;
        ViewTilesRadio.IsCheckedChanged += (_, _) => button.IsVisible = ViewTilesRadio.IsChecked != true;
        // последним в ряду фильтров (WrapPanel): на узком окне переносится, а не налезает на «Список / Плитки»
        WarehouseFiltersRow.Children.Add(button);
        _productsColumnsButton = button;
        ApplyProductColumns();
    }

    private IEnumerable<(string Key, string Title)> HideableProductColumns()
    {
        foreach (var column in ProductsGrid.Columns)
        {
            if (column.SortMemberPath is not { Length: > 0 } key || column.Width.IsStar)
                continue;
            if (key == "PurchasePrice" && !RevisionShowPurchase)
                continue;
            var title = column.Header switch
            {
                TextBlock t => t.Text ?? key,
                string s => s,
                _ => key,
            };
            yield return (key, title);
        }
    }

    /// <summary>2026-12-26 (аудит владельца: «узкая» считалась вместе со скрытыми колонками — спрятанные «Цена»/«Остаток» всё равно отнимали место у названия):
    /// колонка входит в расчёт ширины, если её не спрятали владелец, слепая ревизия или права. «Код» в узкой таблице прячется самим расчётом —
    /// он по-прежнему входит, иначе таблица прыгала бы туда-обратно.</summary>
    private bool ProductColumnTakesRoom(DataGridColumn column)
    {
        if (column.SortMemberPath is not { Length: > 0 } key || column.Width.IsStar)
            return column.IsVisible;
        if (OwnerColumnsMenu.IsHidden(ProductsColumnsKey, column))
            return false;
        return key switch
        {
            "Quantity" => !RevisionStockHidden,
            "PurchasePrice" => RevisionShowPurchase,
            _ => true,
        };
    }

    /// <summary>Видимость колонок таблицы товаров: выбор владельца + правила окна (узко, слепая ревизия, права).</summary>
    private void ApplyProductColumns()
    {
        var compact = ProductsGrid.Classes.Contains("row-compact");
        foreach (var column in ProductsGrid.Columns)
        {
            if (column.SortMemberPath is not { Length: > 0 } key || column.Width.IsStar)
                continue;
            var visible = !OwnerColumnsMenu.IsHidden(ProductsColumnsKey, column);
            if (key == "CodeDisplay")
                visible &= !compact;
            else if (key == "Quantity")
                visible &= !RevisionStockHidden;
            else if (key == "PurchasePrice")
                visible &= RevisionShowPurchase;
            column.IsVisible = visible;
        }
    }
}
