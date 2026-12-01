using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-01 (1.18.0, страница «PLU весовых товаров в каталоге» в Маркетплейсе): 7 кадров НАСТОЯЩИХ окон кассы (светлая тема, 1280×720) на вымышленном магазине:
/// 1 каталог плитками «Классики» (у сыра с фото бейдж «PLU 12»), 2 каталог «Списком» (PLU рядом с названием), 3 поиск «12» — сыр первым, 4 карточка товара (поле «PLU код (для весов)»),
/// 5 «Карточки» (другой вид кассы), 6 «Минимал», 7 весовой товар без PLU и штучные — без бейджа. Включается NURMARKET_MP_SHOTS=1 (см. MarketplaceShots), папка module_plu_catalog.
/// Данные — вымышленные (поддельный сервер UiFake, товары ниже), настоящие данные магазина в кадры не попадают.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceShotsPluCatalogTests
{
    private const string Folder = "module_plu_catalog";
    private static readonly UiSize Hd = new(MarketplaceShots.Width, MarketplaceShots.Height);

    private static int Idx(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => 1, AppLanguage.Uzbek => 2, _ => 0 };

    /// <summary>Вымышленные товары: id, названия ru/ky/uz, цена, остаток, единица, PLU (0 — нет), категории ru/ky/uz, цвет «фото» (пусто — без фото).</summary>
    private static (string Id, string[] Name, int Price, string Qty, string Unit, int Plu, string[] Category, string Photo)[] Goods() =>
    [
        ("pl1", ["Сыр Российский", "Орус быштагы", "Rus pishlog'i"], 690, "12.4", "кг", 12, ["Сыры", "Быштактар", "Pishloqlar"], "cheese"),
        ("pl2", ["Колбаса докторская", "Дарыгерлик колбасасы", "Doktorskaya kolbasa"], 540, "8.2", "кг", 14, ["Колбасы", "Колбасалар", "Kolbasalar"], "sausage"),
        ("pl3", ["Яблоки Голден", "Алма Голден", "Olma Golden"], 120, "25", "кг", 21, ["Фрукты", "Мөмөлөр", "Mevalar"], "apple"),
        ("pl4", ["Бананы", "Банан", "Banan"], 150, "18", "кг", 22, ["Фрукты", "Мөмөлөр", "Mevalar"], ""),
        ("pl5", ["Огурцы свежие", "Жаңы бадыраң", "Yangi bodring"], 110, "14.5", "кг", 31, ["Овощи", "Жашылчалар", "Sabzavotlar"], ""),
        ("pl6", ["Груши сушёные", "Кургатылган алмурут", "Quritilgan nok"], 340, "5", "кг", 0, ["Сухофрукты", "Кургак жемиш", "Quruq meva"], ""),
        ("pl7", ["Хлеб «Бородинский»", "«Бородино» наны", "«Borodino» noni"], 45, "10", "шт", 0, ["Хлеб", "Нан", "Non"], ""),
        ("pl8", ["Молоко 3,2 % 1 л", "Сүт 3,2 % 1 л", "Sut 3,2 % 1 l"], 89, "24", "шт", 0, ["Молочные", "Сүт азыктары", "Sut mahsulotlari"], ""),
        ("pl9", ["Чай чёрный 100 пакетиков", "Кара чай 100 пакет", "Qora choy 100 paketcha"], 310, "30", "шт", 7, ["Чай, кофе", "Чай, кофе", "Choy, qahva"], ""),
        ("pl10", ["Сахар 1 кг", "Кант 1 кг", "Shakar 1 kg"], 98, "150", "шт", 0, ["Бакалея", "Бакалея", "Baqqollik"], ""),
        ("pl11", ["Печенье овсяное 120 г", "Сулу печеньеси 120 г", "Suli pechenesi 120 g"], 65, "40", "шт", 0, ["Сладости", "Таттуулар", "Shirinliklar"], ""),
        ("pl12", ["Вода питьевая 5 л", "Ичүүчү суу 5 л", "Ichimlik suvi 5 l"], 70, "32", "шт", 0, ["Напитки", "Суусундуктар", "Ichimliklar"], ""),
    ];

    private static string GoodsJson(AppLanguage lang)
    {
        var i = Idx(lang);
        var items = Goods().Select((g, n) => new Dictionary<string, object?>
        {
            ["id"] = g.Id,
            ["name"] = g.Name[i],
            ["barcode"] = (4700000200000 + (n + 1) * 37).ToString(CultureInfo.InvariantCulture),
            ["price"] = g.Price.ToString("0.00", CultureInfo.InvariantCulture),
            ["purchase_price"] = (g.Price * 0.7m).ToString("0.00", CultureInfo.InvariantCulture),
            ["quantity"] = g.Qty,
            ["unit"] = g.Unit,
            ["is_weight"] = g.Unit == "кг",
            ["plu"] = g.Plu > 0 ? g.Plu : null,
            ["category"] = g.Category[i],
        });
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["count"] = Goods().Length, ["next"] = null, ["previous"] = null, ["results"] = items });
    }

    /// <summary>Нарисованное «фото» (вымышленное): сыр, колбаса, яблоки — чтобы плитки выглядели как в настоящем магазине.</summary>
    private static string MakePhoto(string kind)
    {
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "mp-plu-photos");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, kind + ".png");
        using var bmp = new SKBitmap(240, 160);
        using (var canvas = new SKCanvas(bmp))
        {
            using var fill = new SKPaint { IsAntialias = true };
            switch (kind)
            {
                case "cheese":
                    canvas.Clear(new SKColor(0xFD, 0xE6, 0x8A));
                    fill.Color = new SKColor(0xF5, 0xB9, 0x0B);
                    foreach (var (x, y, r) in new[] { (50f, 50f, 22f), (120f, 90f, 30f), (190f, 40f, 18f), (70f, 120f, 14f) })
                        canvas.DrawCircle(x, y, r, fill);
                    break;
                case "sausage":
                    canvas.Clear(new SKColor(0xFE, 0xE2, 0xE2));
                    fill.Color = new SKColor(0xE1, 0x7B, 0x7B);
                    canvas.DrawRoundRect(30, 55, 180, 50, 25, 25, fill);
                    fill.Color = new SKColor(0xF4, 0xB4, 0xB4);
                    foreach (var x in new[] { 80f, 120f, 160f })
                        canvas.DrawCircle(x, 80, 9, fill);
                    break;
                default:
                    canvas.Clear(new SKColor(0xDC, 0xFC, 0xE7));
                    fill.Color = new SKColor(0x4A, 0xC2, 0x6B);
                    foreach (var (x, y) in new[] { (70f, 85f), (120f, 70f), (165f, 90f) })
                        canvas.DrawCircle(x, y, 32, fill);
                    break;
            }
        }
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>Фото — на плитках, которые показывает панель каталога кассы (у кэша кассы и панели свои экземпляры товаров).</summary>
    private static void ApplyPhotos(IEnumerable<CatalogProductTileVm> tiles)
    {
        foreach (var tile in tiles)
            if (Goods().FirstOrDefault(g => g.Id == tile.Id) is { Photo.Length: > 0 } g)
            {
                tile.ImageUrl = "https://demo.kg/" + g.Id + ".jpg";
                tile.ProductImagePath = MakePhoto(g.Photo);
            }
    }

    private static async Task<Action> BeginShopAsync(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        var savedShift = PosApp.ActiveShiftId;
        UiFake.Reset();
        UiFake.Server.Server.Reset();
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        UiFake.Server.Json("GET", "/api/main/products/list/", 200, GoodsJson(lang));
        UiFake.Server.StubCheckout();
        UiFake.Server.StubShiftOpen();
        await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        KbShots.SetShift(Guid.NewGuid().ToString());
        TrainingMode.Exit();
        return () =>
        {
            KbShots.SetShift(savedShift);
            UiFake.Reset();
        };
    }

    private static MainWindow OpenMain(string layout)
    {
        UserPreferences.Instance.MainLayoutMode = layout;
        NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(layout);
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using (UiShot.Render(main, Hd)) { }
        main.Activate();
        UiShot.Settle(12, 40);
        return main;
    }

    private static void SwitchLayout(Window main, string layout)
    {
        NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(layout);
        using (UiShot.Render(main, Hd)) { }
        UiShot.Settle(12, 50);
    }

    private static void Search(Window main, string text)
    {
        var box = main.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.Name == "ProductSearchBox");
        UiDrive.Type(main, box, text);
        UiShot.Settle(12, 60);
    }

    private static void ClearSearch(Window main)
    {
        var box = main.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Name == "ProductSearchBox");
        if (box is not null)
            box.Text = "";
        UiShot.Settle(10, 50);
    }

    private static void Save(SKBitmap frame, int number, AppLanguage lang) => MarketplaceShots.Save(frame, Folder, number, lang);

    [AvaloniaFact]
    public async Task PluCatalog_Frames()
    {
        if (!MarketplaceShots.Want(Folder))
            return;
        var savedFlag = UserPreferences.Instance.PluCatalogEnabled;
        var savedAccount = UserPreferences.Instance.LastDataAccountKey;
        var savedLayout = UserPreferences.Instance.MainLayoutMode;
        var savedMode = UserPreferences.Instance.CatalogViewMode;
        var savedGroup = UserPreferences.Instance.CatalogGroupByCategory;
        var savedArea = ModalShell.WorkingAreaForTests;
        var restore = await BeginShopAsync(AppLanguage.Russian);
        MainWindow? main = null;
        try
        {
            ModalShell.WorkingAreaForTests = new Avalonia.Size(Hd.Width, Hd.Height); // окно карточки товара помещается в кадр
            UserPreferences.Instance.LastDataAccountKey = null; // без компании модули сервера не читаются — решает местный признак
            CompanyModules.ResetForTests();
            UserPreferences.Instance.PluCatalogEnabled = true;
            UserPreferences.SetCatalogGroupByCategory(false); // 2026-12-01: без заголовков категорий плиток помещается больше
            TariffGate.RaisePacksChanged();

            foreach (var lang in MarketplaceShots.Langs)
            {
                UiShot.Setup(UiTheme.Light, lang);
                UiShot.ResetPersistedStateForSnapshots();
                UiFake.Server.Json("GET", "/api/main/products/list/", 200, GoodsJson(lang));
                await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());

                // 1, 2, 3, 4 — «Классика»
                UserPreferences.Instance.CatalogViewMode = CatalogViewMode.Cards;
                if (main is null)
                    main = OpenMain(KassaLayouts.Standard);
                else
                    SwitchLayout(main, KassaLayouts.Standard);
                var vm = KbShots.Vm(main);
                UiShot.Setup(UiTheme.Light, lang);
                UiShot.Settle(8, 40);
                ApplyPhotos(vm.Catalog.Products);
                UiShot.Settle(8, 40);
                vm.Catalog.SelectedTabIndex = 1; // вкладка «Весовые»: все шесть весовых товаров на одном экране
                UiShot.Settle(10, 50);
                using (var f1 = KbShots.Frame(main, Hd))
                    Save(f1, 1, lang);
                vm.Catalog.SelectedTabIndex = 0;
                UiShot.Settle(10, 50);

                // 2. «Список»
                vm.Catalog.SetViewMode(CatalogViewMode.Table);
                UiShot.Settle(10, 50);
                using (var f2 = KbShots.Frame(main, Hd))
                    Save(f2, 2, lang);

                // 3. поиск «12»
                Search(main, "12");
                using (var f3 = KbShots.Frame(main, Hd))
                    Save(f3, 3, lang);
                ClearSearch(main);
                vm.Catalog.SetViewMode(CatalogViewMode.Cards);
                UiShot.Settle(8, 50);

                // 4. карточка товара: поле PLU
                var cheese = CatalogCacheService.Products.First(p => p.Id == "pl1");
                using (var baseFrame = KbShots.Frame(main, Hd))
                {
                    var dlg = new ProductEditDialog(null!, cheese);
                    try
                    {
                        dlg.Show();
                        UiShot.Settle(10, 50);
                        using var d = KbShots.Frame(dlg);
                        using var over = KbShots.Overlay(baseFrame, d);
                        Save(over, 4, lang);
                    }
                    finally
                    {
                        dlg.Close();
                        UiShot.Pump();
                    }
                }

                // 7. «Штучные»: у штучных товаров бейджа нет (даже у чая с PLU в карточке)
                vm.Catalog.SelectedTabIndex = 2;
                UiShot.Settle(10, 50);
                using (var f7 = KbShots.Frame(main, Hd))
                    Save(f7, 7, lang);
                vm.Catalog.SelectedTabIndex = 0;
                UiShot.Settle(8, 50);

                // 5. «Карточки»
                SwitchLayout(main, KassaLayouts.Cards);
                UiShot.Setup(UiTheme.Light, lang);
                UiShot.Settle(8, 40);
                using (var f5 = KbShots.Frame(main, Hd))
                    Save(f5, 5, lang);
                // 6. «Минимал»
                SwitchLayout(main, KassaLayouts.Minimal);
                UiShot.Setup(UiTheme.Light, lang);
                UiShot.Settle(8, 40);
                using (var f6 = KbShots.Frame(main, Hd))
                    Save(f6, 6, lang);
            }
        }
        finally
        {
            if (main is not null)
                CloseMain(main);
            ModalShell.WorkingAreaForTests = savedArea;
            UserPreferences.Instance.PluCatalogEnabled = savedFlag;
            UserPreferences.Instance.LastDataAccountKey = savedAccount;
            UserPreferences.Instance.CatalogViewMode = savedMode;
            UserPreferences.SetCatalogGroupByCategory(savedGroup);
            UserPreferences.Instance.MainLayoutMode = savedLayout;
            NurMarketKassa.AvaloniaHost.App.ApplyMainLayoutMode(KassaLayouts.Normalize(savedLayout));
            CompanyModules.ResetForTests();
            restore();
        }
    }

    private static void CloseMain(MainWindow main)
    {
        try { KbShots.Vm(main).Basket.ClearTrainingReceipt(); } catch { /* чек теста не оставляем */ }
        UiRobot.CloseAll();
        UiRobot.Main = null;
        main.Hide(); // закрытие окна кассы подвешивает хост Headless — прячем
        UiShot.Pump();
    }
}
