using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-01 (1.18.0, «максимально лучшее описание» страниц функций Маркетплейса, волна 1 — Весы, Выход мяса, PLU весовых, Смета): полнота дополнений
/// (<see cref="MarketplaceExtras"/>): 3 бейджа, плашка, требования, «Похожие» (существующие карточки), «Что внутри», 6–8 кадров настоящих окон — файл на каждый кадр на ru/ky/uz,
/// подписи и тексты на всех 5 языках (и не копия русского), потолок размера кадра и всей волны; генератор молчит без NURMARKET_MP_SHOTS; страница функции показывает «Как это работает»
/// с кадрами и не налезает на 1024×600 и 1366×768. У «Весов» не осталось старого GIF с отправкой цен «с кассы».</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceExtrasTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "mp-extras-" + Guid.NewGuid().ToString("N")[..8]);
    private IDisposable? _fixture;

    public MarketplaceExtrasTests() => TestHost.Ensure();

    // 2026-12-01: карточка «Весы» есть в каталоге только в программе владельца — тесты страницы и «Похожих» для неё включают режим владельца и возвращают его.
    private static readonly System.Reflection.PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedOwner = AppMode.IsOwner;

    private static void OwnerFor(string id)
    {
        // 2026-12-01: и для страниц, у которых «Похожие» ведут на «Весы» (PLU весовых товаров в каталоге): без режима владельца такой карточки в каталоге нет
        if (id == "scales" || MarketplaceExtras.For(id)?.Related.Contains("scales") == true)
            IsOwnerProp.SetValue(null, true);
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedOwner);
        _fixture?.Dispose();
        ModalShell.WorkingAreaForTests = null;
        TariffDraft.ResetForTests();
    }

    private static string Folder(string id) => id.Replace(':', '_');

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    /// <summary>Функция × язык: тесты по одной функции запускаются фильтром DisplayName~scales (и т. п.).</summary>
    public static IEnumerable<object[]> Languages() =>
        MarketplaceExtras.Ids.SelectMany(id => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }.Select(l => new object[] { id, l }));

    public static IEnumerable<object[]> FunctionIds() => MarketplaceExtras.Ids.Select(id => new object[] { id });

    public static IEnumerable<object[]> PageCases()
    {
        foreach (var id in MarketplaceExtras.Ids)
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek })
            {
                yield return new object[] { id, 1024, 600, lang };
                yield return new object[] { id, 1366, 768, lang };
            }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public void Extras_are_complete_and_translated(string id, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        {
            var x = MarketplaceExtras.For(id);
            x.Should().NotBeNull(id);
            x!.Facts.Should().HaveCount(3, $"{id}: три бейджа ({lang})");
            x.Facts.Should().OnlyContain(f => f.Length > 3 && f.Length <= 42, $"{id}: бейдж короткий ({lang})");
            x.AutoNote.Should().NotBeNullOrWhiteSpace($"{id}: плашка «как работает» ({lang})");
            x.Inside.Count.Should().BeInRange(3, 6, $"{id}: «Что внутри» ({lang})");
            x.Requirements.Count.Should().BeGreaterThanOrEqualTo(2, $"{id}: конкретные требования ({lang})");
            x.Requirements.Should().NotContain(r => r.Contains("Включает и выключает владелец", StringComparison.Ordinal), $"{id}: не общая строка ({lang})");
            x.Related.Count.Should().BeInRange(3, 5, $"{id}: «Похожие» ({lang})");
            x.Related.Should().NotContain(id);
            x.Frames.Count.Should().BeInRange(6, 8, $"{id}: 6–8 кадров");
            x.Frames.Select(f => f.Number).Should().Equal(Enumerable.Range(1, x.Frames.Count), $"{id}: кадры 1..N подряд");
            x.Frames.Should().OnlyContain(f => f.Caption.Length > 5 && f.Caption.Length <= 90, $"{id}: подпись кадра ({lang})");
            if (lang != AppLanguage.Russian)
            {
                UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
                var ru = MarketplaceExtras.For(id)!;
                UiShot.Setup(UiTheme.Light, lang);
                for (var i = 0; i < x.Frames.Count; i++)
                    x.Frames[i].Caption.Should().NotBe(ru.Frames[i].Caption, $"{id} кадр {i + 1}: подпись переведена ({lang})");
                x.AutoNote.Should().NotBe(ru.AutoNote, $"{id}: плашка переведена ({lang})");
                for (var i = 0; i < x.Inside.Count; i++)
                    x.Inside[i].Should().NotBe(ru.Inside[i], $"{id}: «Что внутри» переведено ({lang})");
                for (var i = 0; i < x.Requirements.Count; i++)
                    x.Requirements[i].Should().NotBe(ru.Requirements[i], $"{id}: требования переведены ({lang})");
            }
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(FunctionIds))]
    public void Every_declared_frame_has_files_ru_ky_uz_and_sizes_stay_under_the_cap(string id)
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        long total = 0;
        {
            var x = MarketplaceExtras.For(id)!;
            var dir = Path.Combine(MarketplaceShots.Root, Folder(id));
            foreach (var f in x.Frames)
                foreach (var suffix in new[] { "", ".ky", ".uz" })
                {
                    var path = Path.Combine(dir, $"slide-{f.Number}{suffix}.webp");
                    File.Exists(path).Should().BeTrue($"{id}: нет файла {Path.GetFileName(path)}");
                    var size = new FileInfo(path).Length;
                    size.Should().BeLessThanOrEqualTo(MarketplaceShots.MaxFrameBytes, $"{Path.GetFileName(path)}: кадр тяжелее 80 КБ");
                    total += size;
                }
            // лишних кадров сверх объявленных нет (старые слайды заменены)
            Directory.GetFiles(dir, "slide-*.webp").Select(p => Path.GetFileName(p)).Where(n => System.Text.RegularExpressions.Regex.Match(n, @"^slide-(\d+)").Groups[1].Value is { Length: > 0 } num && int.Parse(num) > x.Frames.Count)
                .Should().BeEmpty($"{id}: нет кадров сверх объявленных");
        }
        total.Should().BeLessThanOrEqualTo(1200L * 1024, "одна функция: кадры не больше ≈1,2 МБ (волна 1 — не больше 4 МБ на платформу)");
    }

    [AvaloniaFact]
    public void Whole_wave_stays_under_4_MB_per_platform()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        long total = 0;
        foreach (var id in MarketplaceExtras.Ids)
        {
            var dir = Path.Combine(MarketplaceShots.Root, Folder(id));
            if (Directory.Exists(dir))
                total += Directory.GetFiles(dir, "slide-*.webp").Sum(p => new FileInfo(p).Length);
        }
        total.Should().BeLessThanOrEqualTo(4L * 1024 * 1024, "волна 1: не больше 4 МБ на платформу");
    }

    [AvaloniaFact]
    public void Scales_has_no_old_gif_that_shows_sending_from_the_till()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        MarketplaceExtras.For("scales")!.ReplaceOldMedia.Should().BeTrue("старый GIF от 24.10 показывает отправку цен с кассы, которой больше нет");
        Directory.GetFiles(Path.Combine(MarketplaceShots.Root, "scales"), "demo*.gif").Should().BeEmpty();
        Directory.GetFiles(Path.Combine(MarketplaceShots.Root, "scales"), "demo*.webp").Should().BeEmpty(); // 2026-12-12: анимации теперь WebP
    }

    /// <summary>2026-12-12 (решение владельца — облегчить APK): анимации Маркетплейса, базы знаний и инструкции весов пережаты из GIF в анимированный WebP
    /// без потерь (кадры-«дельты»). Проигрыватель (KnowledgeBaseWindow.ReadGifFrames) раскладывает все кадры; снимки кадров для сверки с прежними GIF —
    /// %TEMP%\nurmarket-tests\ui-actual\anim-webp\.</summary>
    [AvaloniaFact]
    public void Animated_webp_assets_decode_to_all_frames()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var read = typeof(KnowledgeBaseWindow).GetMethod("ReadGifFrames", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual", "anim-webp");
        Directory.CreateDirectory(dir);
        var expected = new (string File, int Frames)[]
        {
            ("kb/anim-sale.webp", 4), ("kb/anim-owner.ky.webp", 7), ("kb/guide-net.webp", 3),
            ("marketplace/customerdisplay/demo.webp", 9), ("marketplace/labeleditor/demo.ky.webp", 10), ("marketplace/export/demo.webp", 8),
        };
        foreach (var (file, count) in expected)
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://NurMarketKassa.Avalonia/Assets/" + file));
            var frames = (List<(Avalonia.Media.Imaging.Bitmap Frame, TimeSpan Delay)>)read.Invoke(null, [stream])!;
            frames.Should().HaveCount(count, file);
            frames.Should().OnlyContain(f => f.Delay >= TimeSpan.FromMilliseconds(300), file);
            for (var i = 0; i < frames.Count; i++)
                frames[i].Frame.Save(Path.Combine(dir, file.Replace('/', '_') + $"-{i}.png"));
        }
        var items = new LocalMarketplaceCatalogSource(_ => { }).GetItems();
        MarketplaceMedia.ResolveDemo(items.First(i => i.Demo != null && i.MediaFolder == "customerdisplay"))
            .Should().EndWith("/customerdisplay/demo.webp");
    }

    [Fact]
    public void Generator_is_silent_without_the_switch()
    {
        if (Environment.GetEnvironmentVariable("NURMARKET_MP_SHOTS") == "1")
            return; // осознанный запуск генератора
        MarketplaceShots.On.Should().BeFalse();
        foreach (var id in MarketplaceExtras.Ids)
            MarketplaceShots.Want(Folder(id)).Should().BeFalse("без переменной генератор ничего не пишет в Assets");
        MarketplaceShots.Done.Should().BeEmpty();
    }

    [AvaloniaTheory]
    [MemberData(nameof(FunctionIds))]
    public async Task Related_cards_exist_in_the_catalog(string id)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        OwnerFor(id);
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        var ids = new LocalMarketplaceCatalogSource(_ => { }).GetItems().Select(i => i.Id).ToHashSet();
        ids.Should().Contain(id);
        foreach (var rel in MarketplaceExtras.For(id)!.Related)
            ids.Should().Contain(rel, $"{id}: «Похожие» указывает на существующую карточку");
    }

    // 2026-12-01: «Похожие» у PLU весовых не теряет место ни в режиме кассира (карточки «Весы» там нет), ни в режиме владельца.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Plu_related_cards_all_present_in_cashier_and_owner_mode(bool owner)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        IsOwnerProp.SetValue(null, owner);
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        var ids = new LocalMarketplaceCatalogSource(_ => { }).GetItems().Select(i => i.Id).ToHashSet();
        var related = MarketplaceExtras.For("module:plu_catalog")!.Related;
        related.Should().Contain("module:fractional_qty").And.NotContain("scales");
        foreach (var rel in related)
            ids.Should().Contain(rel, $"PLU, режим владельца = {owner}: «Похожие» не теряют карточку {rel}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(PageCases))]
    public async Task Page_shows_steps_player_and_blocks_without_clipping_or_overlap(string id, int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        OwnerFor(id);
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        ModalShell.WorkingAreaForTests = new Size(width, height);
        var window = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(window, new UiSize(width, height))) { }
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            {
                var x = MarketplaceExtras.For(id)!;
                store.OpenItem(id);
                UiShot.Settle(5);
                var player = window.GetVisualDescendants().OfType<MarketplaceStepPlayer>().SingleOrDefault();
                player.Should().NotBeNull($"{id} {lang} {width}: «Как это работает» из кадров");
                player!.StepCount.Should().Be(x.Frames.Count, id);
                foreach (var step in new[] { 0, player.StepCount / 2, player.StepCount - 1 })
                {
                    player.Show(step);
                    UiShot.Settle(2);
                    TextClipChecker.Find(window, $"page-{id}-{step}", Code(lang)).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{id} шаг {step + 1} {lang} {width}×{height}: текст не обрезан");
                    FormFieldsOverlapUiTests.FindViolations(window, $"page-{id}-{step}").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{id} {lang} {width}×{height}: поля и подписи не налезают");
                }
                var all = UiDrive.AllText(window);
                foreach (var block in new[] { x.AutoNote!, x.Inside[0], x.Requirements[0], x.Frames[0].Caption })
                    all.Should().Contain(block, $"{id} {lang}: блок страницы заполнен");
                all.Should().Contain(Tr.T("Как это работает", "Бул кандай иштейт", "How it works", "Nasıl çalışır", "Qanday ishlaydi"));
                all.Should().Contain(Tr.T("Похожие", "Окшоштор", "Similar", "Benzerler", "O'xshashlar"), $"{id}: «Похожие» есть");
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Scales_page_no_longer_says_prices_go_from_the_till()
    {
        await TestHost.WarmAsync();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, lang);
            OwnerFor("scales");
            _fixture?.Dispose();
            _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
            var item = new LocalMarketplaceCatalogSource(_ => { }).GetItems().Single(i => i.Id == "scales");
            item.Tagline.Should().NotContain("с кассы", $"({lang}) старая неверная строка «Цены с кассы — сразу на весы»");
            item.Tagline.Should().NotBe(Tr.T("Цены с кассы — сразу на весы с этикетками", "Кассадагы баалар — дароо этикеткалуу таразага", "Till prices straight to label scales", "Kasa fiyatları doğrudan etiketli teraziye", "Kassa narxlari — to'g'ridan-to'g'ri yorliqli taroziga"));
            item.Demo.Should().BeNull("старый GIF убран");
        }
    }
}
