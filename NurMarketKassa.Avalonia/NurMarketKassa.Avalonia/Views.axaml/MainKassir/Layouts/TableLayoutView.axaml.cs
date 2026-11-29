namespace NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

/// <summary>Раскладка «Табличная» (2026-09-28): чек таблицей, справа быстрые товары и цветные
/// кнопки оплаты. Вся логика — во ViewModel кассы и в <see cref="KassaLayoutBase"/>.</summary>
public partial class TableLayoutView : KassaLayoutBase
{
    public TableLayoutView()
    {
        InitializeComponent();
        RegisterProductList(QuickProductsList);
        SearchBox = ProductSearchBox;
        // 2026-11-28 (адаптация экранов): книжный экран — чек над быстрыми товарами и оплатой, узкий — вкладками (LayoutSplit по ScreenProfile).
        RegisterSplit(SplitGrid, ReceiptPane, PayPane, () => ResText("csh.phone.receipt", "Чек"),
            () => NurMarketKassa.Services.Tr.T("Товары и оплата", "Товарлар жана төлөм", "Items & payment", "Ürünler ve ödeme", "Tovarlar va to‘lov"), firstRatio: 1.2);
    }

    /// <summary>2026-11-28 (Tovi 1024×768): справа быстрые товары занимали 62 % — название позиции чека в таблице сжималось до «Шоко…». В тесном окне колонка уже (50 %, от 280).</summary>
    protected override void OnNarrowChanged(bool narrow, bool shortScreen)
    {
        if (!IsSplitHorizontal)
            return; // 2026-11-28: чек над оплатой / вкладками — колонка справа нулевая (LayoutSplit)
        var side = SplitGrid.ColumnDefinitions[2];
        side.Width = new Avalonia.Controls.GridLength(narrow ? 0.5 : 0.62, Avalonia.Controls.GridUnitType.Star);
        side.MinWidth = narrow ? 280 : 300;
    }
}
