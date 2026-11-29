namespace NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

/// <summary>Раскладка «Минимал» (2026-09-28): крупные цветные плитки, «Текущая продажа» справа и
/// огромная кнопка «Оплатить» с суммой. Вся логика — во ViewModel кассы и в <see cref="KassaLayoutBase"/>.</summary>
public partial class MinimalLayoutView : KassaLayoutBase
{
    public MinimalLayoutView()
    {
        InitializeComponent();
        RegisterProductList(TilesList);
        FitTilesToRow(TilesList, 156, 16);
        SearchBox = ProductSearchBox;
        // 2026-11-28 (адаптация экранов): книжный экран — каталог над чеком, узкий — вкладками «Товары / Чек» (LayoutSplit по ScreenProfile).
        RegisterSplit(SplitRoot, CatalogPane, ReceiptPane, () => ResText("csh.phone.products", "Товары"), () => ResText("csh.phone.receipt", "Чек"));
    }
}
