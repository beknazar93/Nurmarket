namespace NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

/// <summary>Раскладка «Профи» (2026-09-28): тёмная боковая панель разделов (те же команды, что в
/// меню ☰), крупный поиск со списком результатов, чек с блоком покупателя. Вся логика — во
/// ViewModel кассы и в <see cref="KassaLayoutBase"/>.</summary>
public partial class ProLayoutView : KassaLayoutBase
{
    public ProLayoutView()
    {
        InitializeComponent();
        RegisterProductList(ResultsList);
        SearchBox = ProductSearchBox;
        // 2026-11-28 (адаптация экранов): книжный экран — каталог над чеком, узкий — вкладками «Товары / Чек» (LayoutSplit по ScreenProfile).
        RegisterSplit(RootGrid, CatalogPane, ReceiptPane, () => ResText("csh.phone.products", "Товары"), () => ResText("csh.phone.receipt", "Чек"));
    }

    /// <summary>2026-11-28 (Tovi 1024×768): чек справа занимал 360 из 1024 — название позиции сжималось до 70 точек («Стиральн-ый»). В тесном окне чек шире (410–460), список слева уже.</summary>
    protected override void OnNarrowChanged(bool narrow, bool shortScreen)
    {
        if (!IsSplitHorizontal)
            return; // 2026-11-28: каталог над чеком / вкладками — колонка чека нулевая (LayoutSplit)
        var cart = RootGrid.ColumnDefinitions[2];
        cart.MinWidth = narrow ? 410 : 360;
    }
}
