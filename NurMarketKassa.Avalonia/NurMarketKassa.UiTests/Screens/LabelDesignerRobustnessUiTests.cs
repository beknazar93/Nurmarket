using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (владелец, фото: «Ошибка. Произошла ошибка в программе…» в редакторе ценников над шаблоном «★ тест 2»): редактор не падает
/// ни на одном действии — выбор каждого шаблона из списка (готовые и «★» свои, в том числе старые/битые), выделение, перетаскивание, угол, клавиши,
/// кнопки элементов, размеры, сетка, масштаб, отмена, сохранение; в поле «Шаблон» — название того, что правится.</summary>
[Collection("UiScenarios")]
public sealed class LabelDesignerRobustnessUiTests : IDisposable
{
    private readonly bool _savedUnlocked = UserPreferences.Instance.LabelEditorUnlocked;
    private readonly LabelTemplate _savedTemplate = LabelTemplateStore.Load();
    private readonly string? _savedDesigns = UserPreferences.Instance.LabelDesignsJson;

    public LabelDesignerRobustnessUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        LabelDesignLibrary.ResetForTests();
        UserPreferences.Instance.LabelDesignsJson = null;
        LabelDesignLibrary.Shared.Clear();
    }

    public void Dispose()
    {
        UserPreferences.Instance.LabelEditorUnlocked = _savedUnlocked;
        LabelTemplateStore.Save(_savedTemplate);
        LabelDesignLibrary.Shared.Clear();
        UserPreferences.Instance.LabelDesignsJson = _savedDesigns;
        LabelDesignLibrary.ResetForTests();
    }

    private static T Field<T>(LabelDesignerView d, string name) =>
        (T)typeof(LabelDesignerView).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(d)!;

    private static (Window Window, LabelDesignerView View) Open()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = new LabelDesignerView();
        var window = new Window { Content = d };
        using var _ = UiShot.Render(window, new UiSize(1366, 768));
        UiShot.Settle(6);
        return (window, d);
    }

    /// <summary>Свои шаблоны «★ тест», «★ тест 2» — как у владельца на фото; плюс старые/кривые (элемент за полотном, нулевая ширина, без штрихкода, одинаковые id).</summary>
    private static void SeedUserTemplates()
    {
        var t1 = LabelDesignPresets.ById("shelf")!.Build();
        LabelDesignLibrary.Upsert("тест", t1);
        var t2 = LabelTemplate.CreateDefault();
        t2.Sku.Enabled = true;
        t2.Barcode.XMm = 60; // за полотном 40 мм
        t2.Barcode.WidthMm = -5; // отрицательная ширина (старый файл)
        t2.Price.WidthMm = 0;
        t2.Price.HeightMm = 0;
        t2.Extras.Add(new LabelCustomElement { Id = "dup", Kind = LabelExtraKind.FreeText, Text = "А", XMm = 1, YMm = 1, WidthMm = 10, HeightMm = 3 });
        t2.Extras.Add(new LabelCustomElement { Id = "dup", Kind = LabelExtraKind.Brand, XMm = 100, YMm = -3, WidthMm = 0, HeightMm = 0 });
        LabelDesignLibrary.Upsert("тест 2", t2);
        var t3 = LabelTemplate.CreateDefault();
        t3.Barcode.Enabled = false;
        t3.WidthMm = 0;
        t3.HeightMm = 999;
        LabelDesignLibrary.Upsert("без штрихкода", t3);
    }

    [AvaloniaFact]
    public async Task Editor_PickEveryTemplate_ThenSelectDragResizeKeys_NeverThrows()
    {
        await TestHost.WarmAsync();
        UserPreferences.Instance.LabelEditorUnlocked = true;
        SeedUserTemplates();
        var (window, d) = Open();
        try
        {
            var combo = Field<ComboBox>(d, "_presetCombo");
            var count = combo.Items.Count;
            count.Should().Be(LabelDesignPresets.All.Count + 3);
            for (var i = 0; i < count; i++)
            {
                var label = combo.Items[i] as string;
                var act = () => { combo.SelectedIndex = i; UiShot.Settle(3); };
                act.Should().NotThrow($"выбор шаблона «{label}» не роняет редактор");
                combo.Items.Count.Should().Be(count, "список шаблонов не пропадает");
                (combo.SelectedItem as string).Should().Be(label, $"в поле «Шаблон» — «{label}», а не «Шаблон…»");
                foreach (var key in new[] { "barcode", "name", "price", "sku", "unit", "store", "variant" }.Concat(d.WorkingTemplate.Extras.Select(e => "x:" + e.Id)).ToList())
                {
                    var sel = () =>
                    {
                        d.SelectElement(key);
                        UiShot.Settle(1);
                        DragSelected(window, d);
                        ResizeSelected(window, d);
                        d.Focus();
                        foreach (var k in new[] { Key.Left, Key.Right, Key.Up, Key.Down })
                            window.KeyPress(k, RawInputModifiers.None, PhysicalKey.None, null);
                        window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, "d");
                        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
                        window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
                        UiShot.Settle(1);
                    };
                    sel.Should().NotThrow($"шаблон «{label}», элемент {key}");
                }
                foreach (var l in Visible(d.WorkingTemplate))
                {
                    l.WidthMm.Should().BeGreaterThan(0, $"«{label}»: размеры элементов положительные");
                    (l.XMm + l.WidthMm).Should().BeLessThanOrEqualTo(d.WorkingTemplate.WidthMm + 0.01, $"«{label}»: элемент внутри этикетки");
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Поле «Шаблон» показывает правду: что открыто, что выбрано, что после отмены, после «Сохранить» и после «Править» из «Шаблонов»;
    /// «Сохранить» у своего «★»-шаблона перезаписывает и его (раньше правки терялись при повторном выборе).</summary>
    [AvaloniaFact]
    public async Task Editor_TemplateField_ShowsTheEditedTemplate_AndSaveUpdatesMyTemplate()
    {
        await TestHost.WarmAsync();
        UserPreferences.Instance.LabelEditorUnlocked = true;
        LabelTemplateStore.Save(LabelTemplate.CreateDefault());
        SeedUserTemplates();
        var (window, d) = Open();
        try
        {
            var combo = Field<ComboBox>(d, "_presetCombo");
            var simple = LabelDesignPresets.ById("simple")!.Name();
            d.CurrentTemplateTitle.Should().Be(simple, "рабочий шаблон совпадает с «Простой 40×30» — его название в поле");
            (combo.SelectedItem as string).Should().Be(simple);

            combo.SelectedIndex = combo.Items.IndexOf("★ тест");
            UiShot.Settle(3);
            d.CurrentTemplateTitle.Should().Be("★ тест");
            d.WorkingTemplate.WidthMm.Should().Be(58);
            d.Undo();
            UiShot.Settle(3);
            d.CurrentTemplateTitle.Should().Be(simple, "«Отменить» возвращает и прежнее название");
            (combo.SelectedItem as string).Should().Be(simple);

            combo.SelectedIndex = combo.Items.IndexOf("★ тест");
            UiShot.Settle(3);
            d.AddElement(LabelExtraKind.FreeText);
            d.Save();
            UiShot.Settle(3);
            LabelDesignLibrary.Shared.First(m => m.Name == "тест").Template.Extras.Should().Contain(e => e.Kind == LabelExtraKind.FreeText, "«Сохранить» перезаписал «★ тест»");
            LabelTemplateStore.Load().Extras.Should().Contain(e => e.Kind == LabelExtraKind.FreeText, "и сделал его рабочим");
            d.CurrentTemplateTitle.Should().Be("★ тест");
            combo.Items.Count.Should().Be(LabelDesignPresets.All.Count + 3);

            // Готовый шаблон «Сохранить» не перезаписывает (он встроен), но делает рабочим.
            combo.SelectedIndex = combo.Items.IndexOf(simple);
            UiShot.Settle(3);
            d.AddElement(LabelExtraKind.Brand);
            d.Save();
            LabelDesignLibrary.Shared.Should().HaveCount(3);
            d.CurrentTemplateTitle.Should().Be(simple);

            // «Править» из «Шаблонов»: своё — со звёздочкой, неизвестный шаблон — «Без названия».
            d.LoadTemplate(LabelDesignLibrary.Shared.First(m => m.Name == "тест 2").Template, null, "тест 2");
            UiShot.Settle(3);
            d.CurrentTemplateTitle.Should().Be("★ тест 2");
            (combo.SelectedItem as string).Should().Be("★ тест 2");
            d.LoadTemplate(new LabelTemplate { WidthMm = 100, HeightMm = 70 });
            UiShot.Settle(3);
            d.CurrentTemplateTitle.Should().Be(Tr.T("Без названия", "Аталышы жок", "Untitled", "Adsız", "Nomsiz"));
            combo.SelectedIndex.Should().Be(-1);
            combo.PlaceholderText.Should().Be(d.CurrentTemplateTitle);

            // Повторяющиеся id в старом шаблоне исправлены — каждый элемент выбирается отдельно.
            d.LoadTemplate(LabelDesignLibrary.Shared.First(m => m.Name == "тест 2").Template, null, "тест 2");
            d.WorkingTemplate.Extras.Select(e => e.Id).Should().OnlyHaveUniqueItems();
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Размер (список, ширина/высота: пусто, 0, 1, 500, отрицательное, дробное), сетка, масштаб, все кнопки элементов и все свои элементы — без ошибок;
    /// элементы остаются внутри этикетки; переходы Печать/Редактор не теряют «Отменить».</summary>
    [AvaloniaFact]
    public async Task Editor_SizesGridZoomChipsAndEveryElement_Work()
    {
        await TestHost.WarmAsync();
        UserPreferences.Instance.LabelEditorUnlocked = true;
        LabelTemplateStore.Save(LabelTemplate.CreateDefault());
        var (window, d) = Open();
        try
        {
            var wBox = Field<NumericUpDown>(d, "_wBox");
            var hBox = Field<NumericUpDown>(d, "_hBox");
            var act = () =>
            {
                wBox.Value = null;
                UiShot.Settle(1);
                d.WorkingTemplate.WidthMm.Should().Be(40, "пустое поле не меняет размер");
                foreach (var v in new decimal[] { 0, 1, 500, -10, 40.5m, 58 })
                {
                    wBox.Value = v;
                    hBox.Value = v;
                    UiShot.Settle(1);
                    d.WorkingTemplate.WidthMm.Should().BeInRange(LabelDesignerMath.MinSizeMm, LabelDesignerMath.MaxSizeMm);
                }
                var size = Field<ComboBox>(d, "_sizeCombo");
                for (var i = 0; i < size.Items.Count; i++)
                {
                    size.SelectedIndex = i;
                    UiShot.Settle(1);
                }
                var grid = Field<ComboBox>(d, "_gridCombo");
                for (var i = 0; i < grid.Items.Count; i++)
                    grid.SelectedIndex = i;
                foreach (var b in d.GetVisualDescendants().OfType<Button>().Where(b => (b.Content as string) is "−" or "+").ToList())
                    for (var i = 0; i < 12; i++)
                        b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                foreach (var kind in LabelExtras.AllKinds)
                    d.AddElement(kind);
                foreach (var chip in Field<WrapPanel>(d, "_chips").Children.OfType<ToggleButton>().ToList())
                {
                    var key = chip.Tag as string;
                    var c = Field<WrapPanel>(d, "_chips").Children.OfType<ToggleButton>().First(x => (x.Tag as string) == key);
                    c.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    c = Field<WrapPanel>(d, "_chips").Children.OfType<ToggleButton>().First(x => (x.Tag as string) == key);
                    c.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                UiShot.Settle(3);
            };
            act.Should().NotThrow();
            foreach (var l in LabelDesignerMath.Visible(d.WorkingTemplate))
            {
                l.XMm.Should().BeGreaterThanOrEqualTo(0);
                (l.XMm + l.WidthMm).Should().BeLessThanOrEqualTo(d.WorkingTemplate.WidthMm + 0.01);
                (l.YMm + l.HeightMm).Should().BeLessThanOrEqualTo(d.WorkingTemplate.HeightMm + 0.01);
            }
            d.Save();
            var undoCount = Field<System.Collections.ICollection>(d, "_undo").Count;
            undoCount.Should().BeGreaterThan(0);
            d.Reload(); // как переход Печать → Редактор: шаблон не менялся — «Отменить» не очищается
            Field<System.Collections.ICollection>(d, "_undo").Count.Should().Be(undoCount);
        }
        finally
        {
            window.Close();
        }
    }

    private static IEnumerable<LabelElementLayout> Visible(LabelTemplate t) => LabelDesignerMath.Visible(t);

    private static void DragSelected(Window window, LabelDesignerView d)
    {
        var box = d.BoxesCanvas.GetVisualDescendants().OfType<Rectangle>().FirstOrDefault(r => (r.Tag as string) == d.SelectedKey);
        if (box is null)
            return;
        var c = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
        window.MouseDown(c, MouseButton.Left);
        window.MouseMove(new Point(c.X + 20, c.Y + 7));
        window.MouseMove(new Point(c.X + 400, c.Y + 400));
        window.MouseUp(new Point(c.X + 400, c.Y + 400), MouseButton.Left);
        UiShot.Settle(1);
    }

    private static void ResizeSelected(Window window, LabelDesignerView d)
    {
        var grip = d.BoxesCanvas.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => (b.Tag as string) == "grip");
        if (grip is null)
            return;
        var g = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window)!.Value;
        window.MouseDown(g, MouseButton.Left);
        window.MouseMove(new Point(g.X - 2000, g.Y - 2000));
        window.MouseMove(new Point(g.X + 2000, g.Y + 2000));
        window.MouseUp(new Point(g.X + 30, g.Y + 10), MouseButton.Left);
        UiShot.Settle(1);
    }
}
