using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.UiTests.Harness;
using Rongta.Editor;
using Rongta.Scales;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-19: тесты редактора весов Rongta (от Умара, 19.12.2026), перенесённые из Rongta.Tests в окружение кассы (тема и язык кассы, учебные весы RongtaSimulator на этом компьютере;
/// настоящие весы (RONGTA_LIVE) не используются), плюс проверки под запрет владельца «на весах ничего не стирать»: в редакторе нет «Новый товар» и «Удалить товар», запись товаров идёт только
/// ценами и кнопками, на весах после отправок столько же товаров. Проверка полей «не налезают» для окна — в <see cref="FormFieldsOverlapUiTests"/> (n-rongta-editor).</summary>
[Collection("UiScenarios")]
public sealed class RongtaEditorUiTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "rongta-" + Guid.NewGuid().ToString("N")[..8]);

    public RongtaEditorUiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        Rongta.Editor.Motion.ReduceMotion = () => false;
        Loc.Translate = s => s;
        try { Directory.Delete(_folder, true); } catch { /* временная папка */ }
    }

    public static TheoryData<int, int, int> Sizes()
    {
        var d = new TheoryData<int, int, int>();
        foreach (var (w, h) in new[] { (448, 320), (448, 296), (448, 240), (448, 480), (400, 320), (320, 240), (320, 200), (240, 160) })
            for (var t = 0; t < 4; t++)
                d.Add(t, w, h);
        return d;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Ready_templates_fit_every_paper(int template, int w, int h)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = new LabelDocument(LabelDocument.Fresh(template, w, h));
        d.Problems().Select(p => p.Text).Should().BeEmpty();
        (d.ToScale().Width, d.ToScale().Height).Should().Be((w, h));
        d.ToScale().Image.Should().Contain(b => b != 0 || w < 448);
    }

    [AvaloniaFact]
    public async Task Scale_label_comes_back_the_same()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = new LabelDocument();
        var a = d.ToScale();
        var b = new LabelDocument(LabelDocument.FromScale(a)).ToScale();
        b.Image.Should().Equal(a.Image);
        b.Fields.OrderBy(f => f.Field).Should().Equal(a.Fields.OrderBy(f => f.Field));
    }

    [AvaloniaFact]
    public async Task Box_carries_total_and_undo_returns_both()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = new LabelDocument();
        var box = d.Project.Items.First(i => i.Kind == LabelKind.Box);
        var x = d.Find(RongtaField.Total)!.X;
        d.Move(box, -40, 0);
        d.Commit();
        d.Find(RongtaField.Total)!.X.Should().Be(x - 40);
        d.Undo();
        d.Find(RongtaField.Total)!.X.Should().Be(x);
        d.Redo();
        d.Find(RongtaField.Total)!.X.Should().Be(x - 40);
    }

    [AvaloniaFact]
    public async Task Problems_are_found_and_fixed()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = new LabelDocument();
        d.Remove(d.Find(RongtaField.Barcode)!);
        var p = d.Problems().Should().ContainSingle().Subject;
        p.Fix(d);
        d.Find(RongtaField.Barcode).Should().NotBeNull();
        d.Find(RongtaField.Total)!.X = 400;
        d.Problems()[0].Blocks.Should().BeTrue();
        d.Problems()[0].Fix(d);
        d.Problems().Should().NotContain(q => q.Blocks);
    }

    [Fact]
    public void Barcode_is_real_ean13()
    {
        LabelSample.Default.Barcode.Should().Be("2100014003757");
        LabelPainter.Bars(LabelSample.Default.Barcode).Length.Should().Be(95);
    }

    /// <summary>Шрифты Rongta в кассу не взяты (лицензия неясна): поля, которые впечатывают сами весы, рисуются шрифтом кассы. Экранная картинка не пустая, а картинка для весов (Art) от этого не зависит.</summary>
    [AvaloniaFact]
    public async Task Fields_are_drawn_without_rongta_fonts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        typeof(LabelPainter).Assembly.GetManifestResourceNames().Should().NotContain(n => n.EndsWith(".fnt", StringComparison.OrdinalIgnoreCase), "шрифты Rongta не входят в кассу");
        var d = new LabelDocument();
        var fields = d.Project.Items.Where(i => i.Kind == LabelKind.Field).ToList();
        fields.Should().NotBeEmpty();
        using var layer = LabelPainter.Layer(d, fields);
        using var frame = layer.Lock();
        var dots = 0;
        for (var y = 0; y < layer.PixelSize.Height; y++)
            for (var x = 0; x < layer.PixelSize.Width; x += 2)
                if (System.Runtime.InteropServices.Marshal.ReadInt32(frame.Address + y * frame.RowBytes + x * 4) != 0)
                    dots++;
        dots.Should().BeGreaterThan(500, "название, цена, вес, сумма и штрихкод должны быть видны на экране");
    }

    [AvaloniaFact]
    public async Task Hundred_mouse_moves_cost_two_renders()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var canvas = new LabelCanvas { Document = new LabelDocument(), Width = 448, Height = 320 };
        var w = new Window { Width = 448, Height = 320, Content = canvas };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var bar = canvas.Document.Find(RongtaField.Barcode)!;
        var (x, before) = (bar.X, canvas.Renders);
        w.MouseDown(new Point(bar.X + 60, bar.Y + 30), MouseButton.Left);
        for (var i = 1; i <= 100; i++)
            w.MouseMove(new Point(bar.X + 60 + i * 0.5, bar.Y + 30));
        w.MouseUp(new Point(bar.X + 60 + 50, bar.Y + 30), MouseButton.Left);
        bar.X.Should().BeInRange(x + 40, x + 60);
        (canvas.Renders - before).Should().Be(2);
        w.Close();
    }

    private static async Task Until(Func<bool> ok)
    {
        for (var i = 0; i < 400 && !ok(); i++)
        {
            await Task.Delay(25);
            Dispatcher.UIThread.RunJobs();
        }
        ok().Should().BeTrue("не дождались");
    }

    private static Button? Find(Visual root, string text) => root.GetVisualDescendants().OfType<Button>()
        .FirstOrDefault(b => b.IsEffectivelyVisible && (b.Content as string == text || b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text)));

    private static void Click(Visual root, string text)
    {
        Dispatcher.UIThread.RunJobs();
        var button = Find(root, text) ?? throw new InvalidOperationException("Нет кнопки «" + text + "»");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Whole_editor_works_with_a_scale_and_never_wipes_goods()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Rongta.Editor.Motion.ReduceMotion = () => true;
        using var sim = new RongtaSimulator();
        sim.Fill(Enumerable.Range(1, 3000).Select(i => new RongtaItem { Name = i == 1 ? "Помидоры" : "Товар " + i, Lf = i, Code = i, Price = 100 + i % 50 }).ToList());
        var v = new RongtaEditorView(new RongtaEditorOptions { DataFolder = _folder, ShowSimulators = true });
        var w = new Window { Width = 1280, Height = 760, Content = v };
        w.Show();
        _ = Task.Run(() => v.Hub.ConnectAsync(sim.Address));
        await Until(() => v.Hub.Online && v.Hub.Goods.Count == 3000);
        await Until(() => w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "0,375 кг"));

        // этикетка
        v.Open(1);
        Dispatcher.UIThread.RunJobs();
        v.Label.Document.Selected = v.Label.Document.Find(RongtaField.Total);
        v.Label.Document.Commit();
        Click(w, "Отправить на весы");
        await Until(() => v.Hub.Label is not null);
        v.Hub.Label!.Image.Should().Equal(v.Label.Document.ToScale().Image);
        await Until(() => w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Этикетка на весах"));
        _ = v.Label.SizeDialog();
        Click(w, "40 × 30 мм");
        Click(w, "Поставить размер");
        await Until(() => v.Label.Document.Project.W == 320);
        await Until(() => !w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Размер этикетки"));
        _ = v.Label.TemplatesDialog();
        Click(w, "Готово");
        await Until(() => !w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Макеты" && t.Classes.Contains("title")));

        // товары: на экране живут только видимые строки; только цены и кнопки, ничего не добавляется и не удаляется
        v.Open(2);
        Dispatcher.UIThread.RunJobs();
        var list = w.GetVisualDescendants().OfType<ListBox>().First();
        list.ItemCount.Should().Be(3000);
        list.GetVisualDescendants().OfType<ListBoxItem>().Count().Should().BeInRange(5, 40);
        Find(w, "Новый товар").Should().BeNull("новых товаров на весы касса не добавляет");
        list.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Find(w, "Удалить товар").Should().BeNull("товары с весов касса не удаляет");
        var price = w.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "101,00");
        price.Focus();
        price.Text = "77,50";
        list.SelectedIndex = 1; // поле теряет фокус — значение принято
        Dispatcher.UIThread.RunJobs();
        Click(w, "Отправить на весы");
        await Until(() => v.Hub.Goods[0].Price == 77.5m);
        v.Hub.Goods.Count.Should().Be(3000, "после отправки на весах столько же товаров");
        v.Hub.Goods[0].Name.Should().Be("Помидоры");

        // настройки
        v.Open(3);
        Dispatcher.UIThread.RunJobs();
        var speed = w.GetVisualDescendants().OfType<ComboBox>().First();
        speed.SelectedIndex = 4;
        Click(w, "Записать на весы");
        await Until(() => v.Hub.Settings![0x26] == 4);

        // копии: каждая отправка оставила свою; возврат возвращает цены и настройки, товары не стирает
        var copies = v.Hub.Backups();
        copies.Count.Should().BeGreaterThanOrEqualTo(3);
        await Task.Run(() => v.Hub.RestoreFromCopyAsync(copies[^1]));
        v.Hub.Goods.Count.Should().Be(3000);
        v.Hub.Goods[0].Price.Should().Be(101m);
        v.Hub.Settings![0x26].Should().NotBe(4);

        w.Close();
        await v.Hub.DisposeAsync();
    }

    /// <summary>2026-12-19: на кыргызском язык кассы доходит до всех мест: названия и подсказки настроек, варианты выбора, части этикетки, готовые макеты и тексты ошибок весов (с подставленными числами).
    /// Полноту таблицы по исходникам проверяет RongtaEditorStringsTests в обычных тестах; здесь — что перевод действительно подставляется на экране.</summary>
    [AvaloniaFact]
    public async Task Kyrgyz_reaches_settings_label_parts_and_error_texts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Kyrgyz);
        Loc.Translate = RongtaEditorStrings.Lookup;
        Rongta.Editor.Motion.ReduceMotion = () => true;
        var letters = new System.Text.RegularExpressions.Regex("[А-Яа-яЁё]");
        var untouched = new List<string>();
        void Check(string ru)
        {
            if (letters.IsMatch(ru) && Loc.Translate(ru) == ru)
                untouched.Add(ru);
        }
        foreach (var s in RongtaSettings.All)
        {
            Check(s.Category);
            Check(s.Title);
            if (s.Hint.Length > 0)
                Check(s.Hint);
            foreach (var o in s.Options)
                Check(o.Text);
        }
        foreach (var f in LabelDocument.FieldList)
            Check(f.Title);
        foreach (var t in LabelDocument.Templates)
            Check(t);
        untouched.Should().BeEmpty("каждое название, подсказка и вариант настройки весов переведены на кыргызский");
        Loc.Translate("Слишком много товаров: 5. Можно 3000.").Should().Be("Товарлар өтө көп: 5. Эң көбү 3000.");
        Loc.Translate("Весы 192.168.1.5 не отвечают.").Should().Be("192.168.1.5 таразасы жооп бербейт.");
        Loc.Translate("Настройку 0x26 = 9 записать нельзя.").Should().Be("0x26 = 9 жөндөөсүн жазууга болбойт.");
        Loc.F("{0}: не помещается.", "Штрихкод").Should().Be("Штрихкод: батпайт.");
        new LabelDocument().Problems().Should().BeEmpty();

        using var sim = new RongtaSimulator();
        sim.Fill(Enumerable.Range(1, 20).Select(i => new RongtaItem { Name = "Товар " + i, Lf = i, Code = i, Price = 100 + i }).ToList());
        var v = new RongtaEditorView(new RongtaEditorOptions { DataFolder = _folder });
        var w = new Window { Width = 1280, Height = 760, Content = v };
        w.Show();
        _ = Task.Run(() => v.Hub.ConnectAsync(sim.Address));
        await Until(() => v.Hub.Online && v.Hub.Goods.Count == 20 && v.Hub.Settings is not null);
        v.Open(3);
        Dispatcher.UIThread.RunJobs();
        w.GetVisualDescendants().OfType<TextBlock>().Should().Contain(t => t.Text == "Басып чыгаруу ылдамдыгы");
        w.GetVisualDescendants().OfType<ComboBox>().First().Items.Cast<string>().Should().Contain(["эң ылдам", "эң жай"]);
        w.GetVisualDescendants().OfType<TextBox>().Should().Contain(t => t.Watermark == "Жөндөөнү табуу");
        v.Open(1);
        Dispatcher.UIThread.RunJobs();
        w.GetVisualDescendants().OfType<TextBlock>().Should().Contain(t => t.Text == "Баары батат, эч нерсе бири-бирине тийбейт.");
        w.Close();
        await v.Hub.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Editor_has_no_public_way_to_replace_the_goods_list()
    {
        await TestHost.WarmAsync();
        var names = typeof(ScaleHub).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly).Select(m => m.Name).ToList();
        names.Should().NotContain(n => n.Contains("SendGoods", StringComparison.Ordinal) || n == "RestoreAsync");
        names.Should().Contain(["SendChangesAsync", "SendPricesAsync", "SendSettingsAsync", "SendLabelAsync", "RestoreFromCopyAsync", "BackupAsync"]);
        typeof(RongtaEditorWindow).Assembly.Should().NotBeNull();
    }

    [AvaloniaFact]
    public async Task Prices_and_keys_are_sent_in_one_copy_and_goods_stay()
    {
        await TestHost.WarmAsync();
        using var sim = new RongtaSimulator();
        sim.Fill(Enumerable.Range(1, 40).Select(i => new RongtaItem { Name = "Товар " + i, Lf = i, Code = i, Price = 10 + i }).ToList());
        await using var hub = new ScaleHub(new RongtaEditorOptions { DataFolder = _folder });
        await hub.ConnectAsync(sim.Address);
        var keys = (int[])hub.Keys.Clone();
        keys[0] = 7;
        keys[1] = 3;
        await hub.SendChangesAsync(new Dictionary<int, decimal> { [7] = 99.5m }, keys);
        hub.Goods.Count.Should().Be(40);
        hub.Goods.First(g => g.Lf == 7).Price.Should().Be(99.5m);
        hub.Keys[..2].Should().Equal(7, 3);
        hub.Backups().Should().HaveCount(1, "перед записью снимается одна копия");
    }

    [AvaloniaFact]
    public async Task Old_scale_is_read_only()
    {
        await TestHost.WarmAsync();
        using var sim = new RongtaSimulator(RongtaGeneration.V1);
        await using var hub = new ScaleHub(new RongtaEditorOptions { DataFolder = _folder });
        await hub.ConnectAsync(sim.Address);
        hub.Goods.Should().ContainSingle();
        hub.Can(RongtaCan.WriteGoods).Should().BeFalse();
        await FluentActions.Awaiting(() => hub.SendPricesAsync(new Dictionary<int, decimal> { [5] = 1 })).Should().ThrowAsync<RongtaException>();
    }

    [AvaloniaFact]
    public async Task Scale_restart_is_survived()
    {
        await TestHost.WarmAsync();
        var sim = new RongtaSimulator();
        await using var hub = new ScaleHub(new RongtaEditorOptions { DataFolder = _folder });
        await hub.ConnectAsync(sim.Address);
        sim.Dispose();
        await FluentActions.Awaiting(() => hub.WeightAsync()).Should().ThrowAsync<RongtaOfflineException>();
        hub.Online.Should().BeFalse();
    }

    /// <summary>Весовые товары кассы для «Взять цены из кассы»: только весовые, только с номером (закреплённым или PLU карточки), цена как в кассе.</summary>
    [Fact]
    public void Catalog_for_the_editor_takes_weighed_goods_with_a_number_only()
    {
        var apples = new CatalogProductTileVm("a", "Яблоки", "120.50 сом/кг", true) { Plu = 5 };
        var pinned = new CatalogProductTileVm("b", "Груши", "200.00 сом/кг", true) { Plu = 6 };
        var noPlu = new CatalogProductTileVm("c", "Сливы", "90.00 сом/кг", true);
        var piece = new CatalogProductTileVm("d", "Хлеб", "30.00 сом", false) { Plu = 8 };
        var sent = new Dictionary<string, ScaleSentPlu> { ["b"] = new() { Plu = 41 } };
        var items = RongtaEditorWindow.BuildCatalog([apples, pinned, noPlu, piece], sent, 7);
        items.Select(i => (i.Name, i.Lf, i.Price, i.ShelfLifeDays)).Should().Equal(("Яблоки", 5, 120.5m, 7), ("Груши", 41, 200m, 7));
    }
}

