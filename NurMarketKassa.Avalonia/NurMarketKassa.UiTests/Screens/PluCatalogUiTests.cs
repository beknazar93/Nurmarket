using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (владелец: «доп. функция в Маркетплейс — в каталоге с весовыми товарами отображать PLU весовых товаров»; кассир не знает PLU и название весового товара,
/// смотрит по фото и набирает PLU на весах): модуль «PLU весовых товаров в каталоге» (ModuleIds.PluCatalog). Выключен по умолчанию — ни вёрстки, ни поведения не меняет.
/// Включён: у весового товара с PLU — заметный бейдж «PLU 12» (кегль не меньше 12, контраст не хуже 4,5) на плитке «Классики» (на месте значка «Весовой»), в списке, в «Карточках», «Минимале»,
/// «Pro», быстрых плитках «Таблицы», избранных «1С» и быстрых товарах пустого чека; у штучного товара и товара без PLU — ничего. Бейдж не налезает на название, цену, «+», звёздочку,
/// «i» и лупу превью (проверка по настоящей геометрии, на ru / ky / uz, в светлой и тёмной теме). Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual\plu-*.png.</summary>
[Collection("UiScenarios")]
public sealed class PluCatalogUiTests : IDisposable
{
    private readonly bool _flag = UserPreferences.Instance.PluCatalogEnabled;
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
    private readonly CatalogViewMode _mode = UserPreferences.Instance.CatalogViewMode;

    public PluCatalogUiTests()
    {
        TestHost.Ensure();
        UserPreferences.Instance.LastDataAccountKey = null; // без компании модули сервера не читаются — решает местный признак
        CompanyModules.ResetForTests();
    }

    public void Dispose()
    {
        UserPreferences.Instance.PluCatalogEnabled = _flag;
        UserPreferences.Instance.LastDataAccountKey = _account;
        UserPreferences.Instance.CatalogViewMode = _mode;
        CompanyModules.ResetForTests();
    }

    public static IEnumerable<object[]> Cases() =>
        new[] { 560.0, 900, 1400 }.SelectMany(w => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { w, l }));

    private static string Code(AppLanguage l) => l == AppLanguage.Kyrgyz ? "ky" : l == AppLanguage.Uzbek ? "uz" : l == AppLanguage.English ? "en" : l == AppLanguage.Turkish ? "tr" : "ru";

    private static string MakePhoto()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "plu-catalog");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "cheese.png");
        using var bmp = new SKBitmap(240, 160);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(0xFD, 0xE6, 0x8A));
            using var hole = new SKPaint { Color = new SKColor(0xF5, 0xB9, 0x0B), IsAntialias = true };
            foreach (var (x, y, r) in new[] { (50f, 50f, 22f), (120f, 90f, 30f), (190f, 40f, 18f), (70f, 120f, 14f) })
                canvas.DrawCircle(x, y, r, hole);
        }
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>w1 — весовой с фото и PLU 12 (самое длинное название и остаток), w2 — весовой, PLU 1234, w3 — весовой без PLU, p1 — штучный с PLU 7 (бейджа быть не должно), p2 — штучный без PLU.</summary>
    private static void AddPlu(List<CatalogProductTileVm> items)
    {
        var w1 = items.First(t => t.Id == "w1");
        w1.Plu = 12;
        w1.ImageUrl = "https://x.kg/w1.jpg";
        w1.ProductImagePath = MakePhoto();
        items.First(t => t.Id == "w2").Plu = 1234;
        items.First(t => t.Id == "p1").Plu = 7;
        var w3 = new CatalogProductTileVm("w3", "Груши сушёные", "340.00 сом", true) { Unit = "кг", Quantity = 5, Barcode = "0377" };
        ProductUnitNormalizer.ApplyToTile(w3);
        items.Add(w3);
    }

    /// <summary>«Плитки», как если бы кассир нажал «Вид → Плитки» (окно уже 1280 само показывает список — автосписок; выбор кассира его отключает).</summary>
    private static void ChooseCards(CatalogListFixture.Built built) =>
        built.View.GetType().GetMethod("CardView_Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(built.View, [null, null]);

    private static List<PluBadge> Shown(Visual root) => root.GetVisualDescendants().OfType<PluBadge>().Where(b => b.IsEffectivelyVisible).ToList();

    private static void Save(Window w, string name)
    {
        using var shot = UiShot.Render(w);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }

    private static double Luminance(Color c)
    {
        static double Lin(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var (hi, lo) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    private static Rect InWindow(Visual v, Visual window) => new(v.TranslatePoint(default, window) ?? default, v.Bounds.Size);

    /// <summary>Заметность: кегль не меньше 12, контраст подписи с фоном не хуже 4,5, высота не меньше 20, внутри своей плитки.</summary>
    private static void AssertReadable(PluBadge badge, Visual container, string tag)
    {
        var text = badge.GetVisualDescendants().OfType<TextBlock>().First();
        text.FontSize.Should().BeGreaterThanOrEqualTo(12, "бейдж читаемый (кегль не меньше 12) " + tag);
        text.FontWeight.Should().Be(FontWeight.Bold, "бейдж заметный " + tag);
        badge.Bounds.Height.Should().BeGreaterThanOrEqualTo(20, tag);
        (badge.Background as ISolidColorBrush).Should().NotBeNull("фон бейджа — кисть темы " + tag);
        (text.Foreground as ISolidColorBrush).Should().NotBeNull(tag);
        Contrast(((ISolidColorBrush)badge.Background!).Color, ((ISolidColorBrush)text.Foreground!).Color).Should().BeGreaterThanOrEqualTo(4.5, "контраст бейджа " + tag);
        var box = InWindow(badge, container);
        var holder = new Rect(container.Bounds.Size);
        box.Left.Should().BeGreaterThanOrEqualTo(holder.Left - 0.5, "бейдж внутри " + tag);
        box.Right.Should().BeLessThanOrEqualTo(holder.Right + 0.5, "бейдж внутри " + tag);
        box.Bottom.Should().BeLessThanOrEqualTo(holder.Bottom + 0.5, "бейдж внутри " + tag);
        box.Top.Should().BeGreaterThanOrEqualTo(holder.Top - 0.5, "бейдж внутри " + tag);
    }

    // ───────────────────────── «Классика»: плитка ─────────────────────────

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Classic_tile_shows_badge_only_on_weighed_with_plu_and_does_not_overlap(double width, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.PluCatalogEnabled = true;
        var built = CatalogListFixture.Create(width, 760, 0, null, AddPlu);
        try
        {
            ChooseCards(built);
            using var _ = UiShot.Render(built.Window);
            var cards = built.View.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "CardsListBox");
            cards.IsEffectivelyVisible.Should().BeTrue("плитки, не автосписок");

            var badges = Shown(cards);
            badges.Select(b => b.ShownText).Should().BeEquivalentTo("PLU 12", "PLU 1234");
            foreach (var badge in badges)
            {
                var item = badge.GetVisualAncestors().OfType<ListBoxItem>().First();
                var title = ((CatalogProductTileVm)item.DataContext!).Title;
                var tag = $"плитка «{title}» ({width}, {lang})";
                AssertReadable(badge, item, tag);

                // Весовой: значок «Весовой» уступил место бейджу (PLU и так говорит, что товар весовой).
                item.GetVisualDescendants().OfType<Panel>().First(p => p.Classes.Contains("type-badge-host")).IsEffectivelyVisible.Should().BeFalse("значок типа уступил место " + tag);

                var box = InWindow(badge, built.Window);
                foreach (var other in item.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 1 && c.Bounds.Height > 1 && !ReferenceEquals(c, badge) && !c.GetVisualAncestors().Contains(badge)))
                {
                    var interesting = other is TextBlock { Text.Length: > 0 } && !other.Classes.Contains("tile-mono") // буквы названия на подложке — украшение под бейджем
                                      || other is Avalonia.Controls.Shapes.Path || other is PhotoZoomButton || other is Button { Classes: var cl } && cl.Contains("info-btn");
                    if (!interesting)
                        continue;
                    var r = InWindow(other, built.Window);
                    if (other is TextBlock tb)
                        r = new Rect(r.X, r.Y, Math.Min(r.Width, tb.DesiredSize.Width), r.Height); // подпись занимает ширину текста, а не всей выданной колонки
                    var inter = box.Intersect(r);
                    (inter.Width > 1 && inter.Height > 1).Should().BeFalse($"бейдж не налезает на {other.GetType().Name} «{(other as TextBlock)?.Text}» {tag}: бейдж {box}, элемент {r}");
                }
            }

            // Весовой без PLU и штучный с PLU — без бейджа, значок типа на месте.
            var w3 = cards.GetVisualDescendants().OfType<ListBoxItem>().First(i => ((CatalogProductTileVm)i.DataContext!).Id == "w3");
            w3.GetVisualDescendants().OfType<PluBadge>().Single().IsEffectivelyVisible.Should().BeFalse("у товара без PLU бейджа нет");
            w3.GetVisualDescendants().OfType<Panel>().First(p => p.Classes.Contains("type-badge-host")).IsEffectivelyVisible.Should().BeTrue("значок «Весовой» у товара без PLU остался");
            var p1 = cards.GetVisualDescendants().OfType<ListBoxItem>().First(i => ((CatalogProductTileVm)i.DataContext!).Id == "p1");
            p1.GetVisualDescendants().OfType<PluBadge>().Single().IsEffectivelyVisible.Should().BeFalse("у штучного товара бейджа нет, даже если PLU заполнен");

            Save(built.Window, $"plu-classic-tiles-{Code(lang)}-{width:0}");
        }
        finally
        {
            built.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(UiTheme.Light)]
    [InlineData(UiTheme.Dark)]
    public async Task Classic_tile_badge_is_readable_in_both_themes_and_saved_for_eyes(UiTheme theme)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, AppLanguage.Russian);
        UserPreferences.Instance.PluCatalogEnabled = true;
        var built = CatalogListFixture.Create(900, 560, 1, null, AddPlu); // вкладка «Весовые»
        try
        {
            ChooseCards(built);
            using var _ = UiShot.Render(built.Window);
            var badges = Shown(built.View);
            badges.Should().HaveCount(2);
            foreach (var b in badges)
                AssertReadable(b, b.GetVisualAncestors().OfType<ListBoxItem>().First(), $"({theme})");
            Save(built.Window, $"plu-classic-weighted-tab-{theme.ToString().ToLowerInvariant()}");
        }
        finally
        {
            built.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Disabled_module_changes_nothing_in_tiles_and_list()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.PluCatalogEnabled = false;
        UserPreferences.Instance.PluCatalogEnabled.Should().BeFalse();

        string Fingerprint(CatalogViewMode mode, bool withPlu)
        {
            var built = CatalogListFixture.Create(900, 760, 0, null, items =>
            {
                AddPlu(items);
                if (!withPlu)
                    foreach (var t in items)
                        t.Plu = null;
            });
            try
            {
                if (mode == CatalogViewMode.Cards)
                    ChooseCards(built);
                else
                    built.Vm.SetViewMode(mode);
                using var _ = UiShot.Render(built.Window);
                Shown(built.View).Should().BeEmpty("модуль выключен — бейджей нет");
                built.View.GetVisualDescendants().OfType<Panel>().Where(p => p.Classes.Contains("type-badge-host")).Should().NotBeEmpty();
                return string.Join("|", built.View.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0)
                    .Select(c => $"{c.GetType().Name}:{InWindow(c, built.Window)}:{(c as TextBlock)?.Text}"));
            }
            finally
            {
                built.Dispose();
            }
        }

        foreach (var mode in new[] { CatalogViewMode.Cards, CatalogViewMode.Table })
            Fingerprint(mode, true).Should().Be(Fingerprint(mode, false), $"PLU в карточках товаров при выключенном модуле не меняет ни одного прямоугольника ({mode})");
    }

    // ───────────────────────── «Классика»: список ─────────────────────────

    [AvaloniaTheory]
    [InlineData(500.0, AppLanguage.Russian)]
    [InlineData(650.0, AppLanguage.Kyrgyz)]
    [InlineData(1000.0, AppLanguage.Uzbek)]
    [InlineData(1000.0, AppLanguage.Russian)]
    public async Task Classic_list_rows_show_badge_in_the_row_and_do_not_overlap(double width, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.PluCatalogEnabled = true;
        var built = CatalogListFixture.Create(width, 700, 0, null, items =>
        {
            AddPlu(items);
            foreach (var t in items)
                t.Description = "Описание"; // «i» виден — самый тесный случай
        });
        try
        {
            built.Vm.SetViewMode(CatalogViewMode.Table);
            using var _ = UiShot.Render(built.Window);
            var list = built.View.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "TableListBox");
            list.IsEffectivelyVisible.Should().BeTrue();
            var badges = Shown(list);
            badges.Select(b => b.ShownText).Should().BeEquivalentTo("PLU 12", "PLU 1234");
            foreach (var badge in badges)
            {
                var row = badge.GetVisualAncestors().OfType<Grid>().First(g => g.Classes.Contains("tbl-row"));
                var tag = $"({width}, {lang})";
                AssertReadable(badge, row, tag);
                var box = InWindow(badge, built.Window);
                foreach (var tb in row.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text) && !t.Classes.Contains("tile-mono")
                                                                                          && !t.GetVisualAncestors().Contains(badge) && !ReferenceEquals(t.GetVisualAncestors().OfType<PluBadge>().FirstOrDefault(), badge)))
                {
                    var r = InWindow(tb, built.Window);
                    r = new Rect(r.X, r.Y, Math.Min(r.Width, tb.DesiredSize.Width), Math.Min(r.Height, tb.DesiredSize.Height));
                    var inter = box.Intersect(r);
                    (inter.Width > 1 && inter.Height > 1).Should().BeFalse($"бейдж не налезает на «{tb.Text}» {tag}: бейдж {box}, подпись {r}");
                }
                foreach (var btn in row.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && (b.Classes.Contains("info-btn") || b.Classes.Contains("tbl-star"))))
                    box.Intersects(InWindow(btn, built.Window)).Should().BeFalse($"бейдж не налезает на «i» и звезду {tag}");
            }
            Save(built.Window, $"plu-classic-list-{Code(lang)}-{width:0}");
        }
        finally
        {
            built.Dispose();
        }
    }

    // ───────────────────────── включение без перезапуска ─────────────────────────

    [AvaloniaFact]
    public async Task Turning_the_module_on_and_off_redraws_shown_tiles_without_restart()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.PluCatalogEnabled = false;
        var built = CatalogListFixture.Create(900, 700, 0, null, AddPlu);
        try
        {
            ChooseCards(built);
            using var _ = UiShot.Render(built.Window);
            Shown(built.View).Should().BeEmpty();

            // «Включить» в Маркетплейсе: признак + TariffGate.RaisePacksChanged — уже показанные плитки получают бейдж, значок «Весовой» у них уступает.
            UserPreferences.Instance.PluCatalogEnabled = true;
            TariffGate.RaisePacksChanged();
            UiShot.Settle(4);
            Shown(built.View).Select(b => b.ShownText).Should().BeEquivalentTo("PLU 12", "PLU 1234");
            var w1 = built.View.GetVisualDescendants().OfType<ListBoxItem>().First(i => ((CatalogProductTileVm)i.DataContext!).Id == "w1");
            w1.GetVisualDescendants().OfType<Panel>().First(p => p.Classes.Contains("type-badge-host")).IsEffectivelyVisible.Should().BeFalse();

            UserPreferences.Instance.PluCatalogEnabled = false;
            TariffGate.RaisePacksChanged();
            UiShot.Settle(4);
            Shown(built.View).Should().BeEmpty("«Выключить» — бейджи пропали сразу");
            w1.GetVisualDescendants().OfType<Panel>().First(p => p.Classes.Contains("type-badge-host")).IsEffectivelyVisible.Should().BeTrue("значок «Весовой» вернулся");

            // PLU поменяли в Складе (синхронизация) — бейдж на показанной плитке обновился.
            UserPreferences.Instance.PluCatalogEnabled = true;
            TariffGate.RaisePacksChanged();
            UiShot.Settle(4);
            built.Vm.Products.First(p => p.Id == "w2").Plu = 77;
            UiShot.Settle(4);
            Shown(built.View).Select(b => b.ShownText).Should().BeEquivalentTo("PLU 12", "PLU 77");
        }
        finally
        {
            built.Dispose();
        }
    }

    // ───────────────────────── другие виды кассы ─────────────────────────

    private static CatalogProductTileVm Tile(string id, string title, string price, bool weighted, int? plu, string? photo = null)
    {
        var t = new CatalogProductTileVm(id, title, price + " сом", weighted) { Barcode = "46" + (100000000000L + id.GetHashCode() % 1000000).ToString("D11"), Unit = weighted ? "кг" : "шт", Quantity = 31, Plu = plu };
        if (photo is not null)
        {
            t.ImageUrl = "https://x.kg/" + id + ".jpg";
            t.ProductImagePath = photo;
        }
        ProductUnitNormalizer.ApplyToTile(t);
        return t;
    }

    private static CatalogProductTileVm[] LayoutTiles() =>
    [
        Tile("a1", "Сыр «Голландский»", "620.00", true, 12, MakePhoto()),
        Tile("a2", "Абрикос сушёный отборный крупный", "12500.00", true, 1234),
        Tile("a3", "Груши сушёные", "340.00", true, null),
        Tile("a4", "Макароны «Макфа» спагетти 450 г", "85.00", false, 7),
    ];

    /// <summary>Раскладка в окне: список плиток наполняется напрямую (без модели кассы), родители списка делаются видимыми.</summary>
    private static (UserControl View, Window Window, ListBox List) Layout(string kind)
    {
        UserControl view = kind switch
        {
            "cards" => new CardsLayoutView(),
            "minimal" => new MinimalLayoutView(),
            "pro" => new ProLayoutView(),
            _ => new TableLayoutView(),
        };
        view.Resources["LxTileWidth"] = 172.0;
        var window = new Window { Width = 1366, Height = 768, Content = view };
        window.Show();
        UiShot.Settle(6);
        var name = kind switch { "cards" => "CardsList", "minimal" => "TilesList", "pro" => "ResultsList", _ => "QuickProductsList" };
        var list = view.FindControl<ListBox>(name)!;
        foreach (var a in list.GetVisualAncestors().OfType<Control>())
            a.IsVisible = true;
        return (view, window, list);
    }

    [AvaloniaTheory]
    [InlineData("cards", AppLanguage.Russian)]
    [InlineData("cards", AppLanguage.Kyrgyz)]
    [InlineData("minimal", AppLanguage.Russian)]
    [InlineData("minimal", AppLanguage.Uzbek)]
    [InlineData("pro", AppLanguage.Russian)]
    [InlineData("pro", AppLanguage.Kyrgyz)]
    [InlineData("table", AppLanguage.Russian)]
    [InlineData("table", AppLanguage.Uzbek)]
    public async Task Other_layouts_show_badge_and_it_does_not_overlap(string kind, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.PluCatalogEnabled = true;
        var (view, window, list) = Layout(kind);
        try
        {
            list.ItemsSource = LayoutTiles();
            UiShot.Settle(8);
            UiShot.Render(window).Dispose();

            var badges = Shown(list);
            badges.Select(b => b.ShownText).Should().BeEquivalentTo("PLU 12", "PLU 1234");
            foreach (var badge in badges)
            {
                var item = badge.GetVisualAncestors().OfType<ListBoxItem>().First();
                var tag = $"({kind}, {lang}, {((CatalogProductTileVm)item.DataContext!).Title})";
                AssertReadable(badge, item, tag);
                OverlapProbe.Find(item, 2).Where(s => s.Contains("PLU")).Should().BeEmpty("бейдж не налезает на другие подписи " + tag);
                var box = InWindow(badge, window);
                foreach (var btn in item.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && !ReferenceEquals(c, badge) && (c is PhotoZoomButton || c is Border { Width: 30, Height: 30 })))
                {
                    var r = InWindow(btn, window);
                    (box.Intersect(r) is { Width: > 1, Height: > 1 }).Should().BeFalse($"бейдж не налезает на лупу и «+» {tag}");
                }
            }
            list.GetVisualDescendants().OfType<PluBadge>().Count(b => b.IsEffectivelyVisible).Should().Be(2, "у штучного и у весового без PLU бейджа нет");

            if (kind == "table")
            {
                var heights = list.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("tb-quick")).Select(b => (b.Classes.Contains("plu-shown"), b.Bounds.Height)).ToList();
                heights.Where(h => h.Item1).Should().OnlyContain(h => h.Item2 >= 96, "плитка с бейджем выше");
                heights.Where(h => !h.Item1).Should().OnlyContain(h => h.Item2 >= 70, "остальные плитки — прежняя высота или равны ей по строке сетки");
            }
            Save(window, $"plu-layout-{kind}-{Code(lang)}");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData("cards")]
    [InlineData("minimal")]
    [InlineData("pro")]
    [InlineData("table")]
    public async Task Other_layouts_are_unchanged_when_the_module_is_off(string kind)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.PluCatalogEnabled = false;

        string Fingerprint(bool withPlu)
        {
            var (view, window, list) = Layout(kind);
            try
            {
                var tiles = LayoutTiles();
                if (!withPlu)
                    foreach (var t in tiles)
                        t.Plu = null;
                list.ItemsSource = tiles;
                UiShot.Settle(8);
                UiShot.Render(window).Dispose();
                Shown(list).Should().BeEmpty("модуль выключен");
                return string.Join("|", list.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0)
                    .Select(c => $"{c.GetType().Name}:{InWindow(c, window)}:{(c as TextBlock)?.Text}"));
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }

        Fingerprint(true).Should().Be(Fingerprint(false), $"раскладка «{kind}»: PLU в данных при выключенном модуле не двигает ни одного элемента");
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    public async Task OneC_favorites_and_empty_receipt_quick_products_show_the_badge(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.PluCatalogEnabled = true;

        // 1С: избранные товары — чипы «название + цена + PLU».
        var onec = new OneCLayoutView();
        var w1 = new Window { Width = 1366, Height = 768, Content = onec };
        try
        {
            w1.Show();
            UiShot.Settle(6);
            var favorites = onec.GetVisualDescendants().OfType<ItemsControl>().First(ic => ic.ItemTemplate is DataTemplate { DataType: { } t } && t == typeof(CatalogProductTileVm));
            foreach (var a in favorites.GetVisualAncestors().OfType<Control>())
                a.IsVisible = true;
            favorites.ItemsSource = LayoutTiles();
            UiShot.Settle(8);
            UiShot.Render(w1).Dispose();
            var badges = Shown(favorites);
            badges.Select(b => b.ShownText).Should().BeEquivalentTo("PLU 12", "PLU 1234");
            foreach (var badge in badges)
            {
                var chip = badge.GetVisualAncestors().OfType<Button>().First();
                AssertReadable(badge, chip, $"(1С, {lang})");
                OverlapProbe.Find(chip, 2).Where(s => s.Contains("PLU")).Should().BeEmpty($"бейдж не налезает на цену и название в чипе избранного ({lang})");
            }
            Save(w1, $"plu-onec-{Code(lang)}");
        }
        finally
        {
            w1.Close();
            UiShot.Pump();
        }

        // Быстрые товары пустого чека (панель чека классического вида): плитка 168×80 — цена справа, бейдж слева.
        var basket = new NurMarketKassa.AvaloniaHost.Views.Main.Controls.BasketPanelView();
        var w2 = new Window { Width = 700, Height = 700, Content = basket };
        try
        {
            w2.Show();
            UiShot.Settle(6);
            var quick = basket.GetVisualDescendants().OfType<ItemsControl>().First(ic => ic.ItemTemplate is DataTemplate { DataType: { } t } && t == typeof(CatalogProductTileVm));
            foreach (var a in quick.GetVisualAncestors().OfType<Control>())
                a.IsVisible = true;
            quick.ItemsSource = LayoutTiles();
            UiShot.Settle(8);
            UiShot.Render(w2).Dispose();
            var badges = Shown(quick);
            badges.Select(b => b.ShownText).Should().BeEquivalentTo("PLU 12", "PLU 1234");
            foreach (var badge in badges)
            {
                var tile = badge.GetVisualAncestors().OfType<Button>().First();
                AssertReadable(badge, tile, $"(быстрые товары, {lang})");
                OverlapProbe.Find(tile, 2).Where(s => s.Contains("PLU")).Should().BeEmpty($"бейдж не налезает на цену и название быстрого товара ({lang})");
            }
            Save(w2, $"plu-quick-products-{Code(lang)}");
        }
        finally
        {
            w2.Close();
            UiShot.Pump();
        }
    }

    // ───────────────────────── карточка в Маркетплейсе ─────────────────────────

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task Marketplace_card_is_free_off_by_default_has_own_icon_and_description_in_every_language(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.PluCatalogEnabled = false;
        var card = new LocalMarketplaceCatalogSource(_ => { }).GetItems().Single(i => i.Id == "module:" + ModuleIds.PluCatalog);
        card.Kind.Should().Be(MarketplaceKind.Feature);
        card.Status.Should().Be(MarketplaceStatus.Available, "по умолчанию выключено");
        card.Price.Should().BeNull("бесплатно, цену сервер не задаёт");
        card.IconKey.Should().Be("plu-label-tag").And.NotBe("puzzle-outline");
        MarketplaceIcons.Has(card.IconKey).Should().BeTrue();
        card.Title.Should().Contain("PLU");
        card.Line.Length.Should().BeInRange(25, 140);
        card.LongDescription.Length.Should().BeGreaterThan(300, "«Что делает» с примером");
        card.HowTo.Should().HaveCountGreaterThanOrEqualTo(2);
        card.Audience.Should().NotBeEmpty();
        card.MockDemo.Should().HaveCountGreaterThanOrEqualTo(3, "демонстрация работы");
        card.Primary.Should().NotBeNull("«Включить»");
        card.Secondary.Should().BeEmpty("пока выключено, выключать нечего");

        UserPreferences.Instance.PluCatalogEnabled = true;
        var on = new LocalMarketplaceCatalogSource(_ => { }).GetItems().Single(i => i.Id == "module:" + ModuleIds.PluCatalog);
        on.Status.Should().Be(MarketplaceStatus.Installed);
        on.Primary.Should().BeNull();
        on.Secondary.Should().HaveCount(1, "«Выключить»");
    }
}
