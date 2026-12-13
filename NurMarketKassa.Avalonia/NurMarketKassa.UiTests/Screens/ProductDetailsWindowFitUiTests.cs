using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-10 (снимок владельца с Android-планшета 2560×1600: карточка «Товар» обрезана справа — таблица «Характеристики», описание и «Добавить в чек» уходили
/// за правый край окна). Карточка с длинным описанием и полной таблицей характеристик на экранах планшета и ПК: окно помещается в экран, всё внутри — в ширине окна
/// (кнопки «Закрыть» и «Добавить в чек» видны целиком), текст не обрезан и поля не налезают.</summary>
[Collection("UiScenarios")]
public sealed class ProductDetailsWindowFitUiTests
{
    public static IEnumerable<object[]> Cases() =>
        from s in new UiSize[] { new(1280, 800), new(1366, 768), new(1920, 1080), new(1024, 768) }
        from v in new (UiTheme Theme, AppLanguage Lang)[] { (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz) }
        select new object[] { s.Width, s.Height, v.Theme, v.Lang };

    private static CatalogProductTileVm Product() => new("p-details-1", "Aos Extra pover 450гр бальзам для мытья посуды с очень длинным названием", "50.00 сом", false)
    {
        Quantity = 2,
        Unit = "шт",
        Barcode = "4604049095438",
        Article = "0109",
        ProductCode = "0109",
        Country = "Россия",
        Category = "Парфюм",
        Brand = "Aos",
        Description = "Густой бальзам для посуды объемом 450 г эффективно удаляет жир и загрязнения даже в холодной воде. Бережно относится к коже рук, образует обильную пену и легко смывается."
                      + "\nДозировка: одна капля на литр воды. Не содержит фосфатов. Хранить в сухом месте при температуре от +5 до +30 градусов."
                      + "\nСрок годности 36 месяцев с даты производства, указанной на упаковке.",
    };

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task ProductDetails_FitsWindow_NothingClippedOnTheRight(int width, int height, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiFake.Reset();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new ProductDetailsWindow(Product(), () => { }), "product-details", theme, lang, new UiSize(width, height));
    }
}
