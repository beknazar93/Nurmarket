using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Rongta.Scales;

namespace Rongta.Editor;

/// <summary>Редактор этикетки: слева части, в середине бумага, справа то, что выбрано.</summary>
internal sealed class LabelPage : UserControl
{
    private readonly RongtaEditorView _view;
    private readonly LabelCanvas _canvas = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _parts = Ui.Col(4), _notes = Ui.Col(6);
    private readonly ContentControl _props = new();
    private readonly Button _undo, _redo, _size, _send, _lang;
    private string? _onScale;
    private LabelItem? _propsOf;
    private bool _propsShown;
    private Action _refresh = () => { };
    private LabelItem?[] _partsOf = Array.Empty<LabelItem?>();

    public LabelPage(RongtaEditorView view)
    {
        _view = view;
        _undo = Ui.Button("", () => Document.Undo(), "", "undo").Tip("Отменить");
        _redo = Ui.Button("", () => Document.Redo(), "", "redo").Tip("Вернуть отменённое");
        _size = Ui.Button("", () => _ = SizeDialog());
        _send = Ui.Button("Отправить на весы", Send, "go", "send");
        _lang = Ui.Button("", () => _ = LanguageDialog(), "wide"); // 2026-12-19: язык надписей на бумажной этикетке
        var bar = Ui.Columns("*,Auto", Ui.Row(8, Ui.Button("Макеты", () => _ = TemplatesDialog()), _size, _undo, _redo), Ui.Row(8, Ui.Button("Пробная печать", () => _ = TestPrint()), _send));
        bar.Margin = new Thickness(0, 0, 0, 12);
        var add = new WrapPanel();
        foreach (var (name, make) in new (string, Action)[]
                 {
                     ("Надпись", () => Document.Add(new LabelItem { Kind = LabelKind.Text, Text = LabelLang.Print("Надпись"), Size = 20 })),
                     ("Линия", () => Document.Add(new LabelItem { Kind = LabelKind.Line, W = Document.Project.W / 2, H = 3 })),
                     ("Рамка", () => Document.Add(new LabelItem { Kind = LabelKind.Box, W = 160, H = 70 })),
                     ("Картинка", () => _ = AddPicture()),
                 })
        {
            var b = Ui.Button(name, make);
            b.Margin = new Thickness(0, 0, 6, 6);
            add.Children.Add(b);
        }
        var desk = Ui.Panel(_canvas, "desk");
        desk.Padding = new Thickness(24);
        _notes.Margin = new Thickness(0, 12, 0, 0);
        // Кнопки над всей страницей: в узком окне кассы середина слишком тесная для них.
        Content = Ui.Rows("Auto,*", bar, Ui.Columns("240,12,*,12,270", Ui.Panel(Ui.Scroll(Ui.Col(12, Ui.Text("Что на этикетке", "head"), _parts, Ui.Text("Добавить", "head"), add, Ui.Text("Язык этикетки", "head"), _lang))), new Panel(),
            Ui.Rows("*,Auto", desk, _notes), new Panel(), Ui.Panel(Ui.Scroll(_props))));
        _canvas.Document = Document;
        Document.Changed += Show;
        _canvas.SelectionChanged += ShowSelection;
        view.Hub.Loaded += () => Dispatcher.UIThread.Post(FromScale);
        Show();
    }

    public LabelDocument Document { get; } = new();

    private void FromScale()
    {
        if (_view.Hub.Goods.FirstOrDefault(g => g.Price > 0) is { } g)
            Document.Sample = new LabelSample(g.Name, g.Price, g.Lf, g.Code, g.ShelfLifeDays, 0.375m);
        // Своё несохранённое не затираем: с весов берём, только если здесь ещё ничего не делали.
        if (_view.Hub.Label is { } l && !Document.CanUndo)
        {
            Document.Open(LabelDocument.FromScale(l));
            _onScale = Document.Project.ToJson();
        }
        else
            _canvas.Rebuild();
        Show();
    }

    private void Show()
    {
        _size.Content = Loc.T("Размер") + ": " + LabelDocument.PaperName(Document.Project.W, Document.Project.H);
        _lang.Content = LabelLang.Choice == LabelLang.Auto ? Loc.T("Как в кассе") + ": " + LabelLang.Title(LabelLang.Current) : LabelLang.Title(LabelLang.Current);
        _undo.IsEnabled = Document.CanUndo;
        _redo.IsEnabled = Document.CanRedo;
        _notes.Children.Clear();
        var problems = Document.Problems();
        if (problems.Count == 0)
            _notes.Children.Add(new Border { Classes = { "note", "good" }, Child = new TextBlock { Text = Loc.T("Всё помещается, ничего не налезает."), VerticalAlignment = VerticalAlignment.Center } });
        foreach (var p in problems.Take(3))
            _notes.Children.Add(new Border
            {
                Classes = { "note", p.Blocks ? "bad" : "warn" },
                Child = Ui.Columns("*,Auto", new TextBlock { Text = p.Text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, Ui.Button(p.Button, () => p.Fix(Document))),
            });
        ShowSelection();
    }

    /// <summary>Части и поля пересобираем, только если сменился их состав. Иначе поле теряет курсор, а кнопка нажатие.</summary>
    private void ShowSelection()
    {
        var parts = LabelDocument.FieldList.Select(f => Document.Find(f.Field)).Concat(Document.Project.Items.Where(i => i.Kind != LabelKind.Field)).ToArray();
        if (!parts.SequenceEqual(_partsOf) || _parts.Children.Count == 0)
        {
            _partsOf = parts;
            BuildParts();
        }
        foreach (var b in _parts.GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("part")))
        {
            b.Classes.Set("sel", b.Tag is LabelItem i && i == Document.Selected);
            if (b.Tag is LabelItem { Kind: not LabelKind.Field } own)
                b.Content = LabelDocument.NameOf(own);
        }
        if (_propsShown && _propsOf == Document.Selected)
        {
            _refresh();
            return;
        }
        _propsOf = Document.Selected;
        _propsShown = true;
        _refresh = () => { };
        _props.Content = Document.Selected is { } s ? Props(s) : Hint();
    }

    private void BuildParts()
    {
        _parts.Children.Clear();
        foreach (var f in LabelDocument.FieldList)
        {
            var item = Document.Find(f.Field);
            var on = new CheckBox { IsChecked = item is not null, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center };
            Avalonia.Automation.AutomationProperties.SetName(on, f.Title);
            on.IsCheckedChanged += (_, _) => Document.Toggle(f.Field);
            var name = Ui.Button(f.Title, () => Select(item), "part plain start wide");
            name.Tag = item;
            name.IsEnabled = item is not null;
            _parts.Children.Add(Ui.Columns("36,*", on, name));
        }
        foreach (var i in Document.Project.Items.Where(i => i.Kind != LabelKind.Field))
        {
            var b = Ui.Button(LabelDocument.NameOf(i), () => Select(i), "part plain start wide");
            b.Tag = i;
            _parts.Children.Add(b);
        }
    }

    private void Select(LabelItem? i)
    {
        Document.Selected = i;
        _canvas.InvalidateVisual();
        ShowSelection();
    }

    private Control Hint() => Ui.Col(12, Ui.Text("Как пользоваться", "head"),
        Ui.Text("1. Нажмите на часть этикетки."), Ui.Text("2. Перетащите её или поменяйте здесь."), Ui.Text("3. Нажмите «Отправить на весы»."),
        Ui.Text("Испортить нельзя: есть «Отменить», а прежняя этикетка сохраняется копией.", "soft"),
        Ui.Button("Очистить этикетку", () =>
        {
            Document.Project.Items.Clear();
            Document.Commit();
            _view.Toast("Этикетка пустая", "Вернуть", Document.Undo);
        }, "wide del"));

    private Control Props(LabelItem i)
    {
        var head = Ui.Text(LabelDocument.NameOf(i), "head");
        _refresh = () => head.Text = LabelDocument.NameOf(i);
        var all = Ui.Col(14, head);
        if (i.Fixed)
            all.Children.Add(Ui.Text("Эти линии и подписи лежали на весах одной картинкой. Двигать их по одной нельзя: уберите рисунок и нарисуйте свои.", "soft"));
        var title = i.Kind switch { LabelKind.Text => "Что написать", LabelKind.Box => "Заголовок рамки", LabelKind.Field when i.Field is not (RongtaField.Barcode or RongtaField.Name) => "Подпись сверху", _ => null };
        if (title is not null)
            all.Children.Add(Ui.Labeled(title, Ui.Input(i.Text, i.Kind == LabelKind.Text ? "" : "без подписи", s =>
            {
                i.Text = i.Kind == LabelKind.Text && s.Trim().Length == 0 ? LabelLang.Print("Надпись") : s.Trim();
                Document.KeepInside(i);
                Document.Commit();
            })));
        if (i.Kind == LabelKind.Field)
            all.Children.Add(Ui.Text(i.Field == RongtaField.Barcode ? "Размер штрихкода меняют сами весы. Слева и справа оставьте пустое место." : Loc.F("Весы впишут сами: {0}", Document.Sample.Text(i.Field)), "soft"));
        if (i.Kind is LabelKind.Text or LabelKind.Line || i.Kind == LabelKind.Field && i.Field != RongtaField.Barcode)
        {
            var now = i.Kind == LabelKind.Line ? "толщина" : LabelDocument.SizeName(i);
            var t = Ui.Text(now);
            t.TextAlignment = Avalonia.Media.TextAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            if (i.Kind != LabelKind.Line)
                _refresh += () => t.Text = LabelDocument.SizeName(i);
            all.Children.Add(Ui.Labeled("Размер", Ui.Columns("Auto,*,Auto", Ui.Button("−", () => Document.Resize(i, -1)).Tip("Меньше"), t, Ui.Button("+", () => Document.Resize(i, 1)).Tip("Больше"))));
        }
        if (i.Kind == LabelKind.Line)
            all.Children.Add(Ui.Button("Повернуть", () =>
            {
                (i.W, i.H) = (i.H, Math.Min(i.W, Document.Project.H - 8));
                Document.KeepInside(i);
                Document.Commit();
            }, "wide"));
        if (i.Kind is LabelKind.Line or LabelKind.Box or LabelKind.Image && !i.Fixed)
            all.Children.Add(Ui.Text("Чтобы растянуть, потяните за кружок в углу.", "soft"));
        if (!i.Fixed)
        {
            Button Arrow(string icon, string tip, int dx, int dy) => Ui.Button("", () =>
            {
                Document.Move(i, dx, dy);
                Document.Commit();
            }, "", icon).Tip(tip);
            var arrows = Ui.Row(6, Arrow("left", "Влево", -4, 0), Arrow("up", "Вверх", 0, -4), Arrow("down", "Вниз", 0, 4), Arrow("right", "Вправо", 4, 0));
            all.Children.Add(Ui.Labeled("Подвинуть", arrows));
            if (i.Kind == LabelKind.Field && i.Field == RongtaField.Name)
                all.Children.Add(Ui.Text("Название весы всегда ставят по центру.", "soft"));
            else
                all.Children.Add(Ui.Button("Поставить по центру", () =>
                {
                    var a = Document.Area(i);
                    Document.Move(i, (int)Math.Round((Document.Project.W - a.Width) / 2 - a.X), 0);
                    Document.Commit();
                }, "wide"));
        }
        all.Children.Add(Ui.Button("Убрать с этикетки", () =>
        {
            Document.Remove(i);
            _view.Toast(Loc.F("Убрано: {0}", LabelDocument.NameOf(i)), "Вернуть", Document.Undo);
        }, "wide del", "trash"));
        return all;
    }

    private async Task AddPicture()
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Loc.T("Картинка для этикетки"), FileTypeFilter = new[] { FilePickerFileTypes.ImageAll } });
        if (files.Count == 0)
            return;
        try
        {
            await using var s = await files[0].OpenReadAsync();
            // Весы печатают 448 точек: фото на 12 мегапикселей уменьшаем сразу при чтении.
            using var b = Bitmap.DecodeToWidth(s, RongtaLabel.MaxWidth);
            using var m = new MemoryStream();
            b.Save(m);
            Document.Add(new LabelItem { Kind = LabelKind.Image, W = 96, H = Math.Clamp(96 * b.PixelSize.Height / b.PixelSize.Width, 8, Document.Project.H), Picture = m.ToArray() });
        }
        catch (Exception)
        {
            await _view.Ask("Не получилось", "Это не картинка. Выберите файл PNG или JPG.", "Понятно");
        }
    }

    // ---------- окна ----------

    internal Task<int> SizeDialog()
    {
        var (w, h) = (Document.Project.W, Document.Project.H);
        var source = Document.Project.Clone();
        var was = new LabelDocument(source).Problems().Count;
        var preview = new LabelCanvas { MaxHeight = 230, IsHitTestVisible = false, Focusable = false };
        var keep = new RadioButton { GroupName = "rongta-size", Content = Loc.T("Подогнать мой макет") };
        var fresh = new RadioButton { GroupName = "rongta-size", Content = Loc.T("Расставить заново") };
        var chips = new WrapPanel();
        var mine = false;
        TextBox wBox = null!, hBox = null!;
        var showing = false;
        void Draw()
        {
            showing = true;
            var fit = LabelDocument.ScaleTo(source, w, h);
            // Если подогнанному тесно, сами предлагаем готовый макет.
            if (!mine)
                (fresh.IsChecked, keep.IsChecked) = new LabelDocument(fit).Problems().Count > was ? (true, false) : (false, true);
            preview.Document = new LabelDocument(keep.IsChecked == true ? fit : LabelDocument.Fresh(0, w, h)) { Sample = Document.Sample };
            wBox.Text = (w == 448 ? 58 : w / 8).ToString();
            hBox.Text = (h / 8).ToString();
            foreach (var c in chips.Children)
                c.Classes.Set("sel", c.Tag is ValueTuple<int, int> t && t == (w, h));
            showing = false;
        }
        void Typed(string s, bool width)
        {
            if (showing)
                return;
            if (double.TryParse(s.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mm))
            {
                if (width)
                    w = mm >= 57 ? 448 : (int)Math.Clamp(Math.Round(mm), 25, 56) * 8;
                else
                    h = (int)Math.Clamp(Math.Round(mm), 20, 60) * 8;
            }
            Draw();
        }
        wBox = Ui.Input("", "", s => Typed(s, true));
        hBox = Ui.Input("", "", s => Typed(s, false));
        foreach (var size in new[] { (448, 320), (448, 240), (448, 480), (400, 320), (320, 240), (320, 200), (240, 160) })
        {
            var b = Ui.Button(LabelDocument.PaperName(size.Item1, size.Item2), () =>
            {
                (w, h) = size;
                Draw();
            });
            b.Tag = size;
            b.Margin = new Thickness(0, 0, 6, 6);
            chips.Children.Add(b);
        }
        foreach (var r in new[] { keep, fresh })
            r.Click += (_, _) =>
            {
                mine = true;
                Draw();
            };
        Draw();
        var body = Ui.Col(14, Ui.Text("Померьте одну этикетку линейкой вместе с белыми полями.", "soft"), chips,
            Ui.Columns("140,20,*", Ui.Col(10, Ui.Labeled("Ширина, мм", wBox), Ui.Labeled("Высота, мм", hBox), Ui.Text("Ширина 25–58, высота 20–60.", "soft")), new Panel(), preview), Ui.Row(20, keep, fresh));
        return Finish();

        async Task<int> Finish()
        {
            var r = await _view.Ask("Размер этикетки", body, 640, "Отмена", "Поставить размер");
            if (r == 1 && ((w, h) != (Document.Project.W, Document.Project.H) || fresh.IsChecked == true))
            {
                Document.Open(preview.Document!.Project);
                _view.Toast(Loc.F("Размер {0}", LabelDocument.PaperName(w, h)), "Отменить", Document.Undo);
            }
            return r;
        }
    }

    /// <summary>2026-12-19: «Язык этикетки». Выбор действует на готовые макеты и новые части; макет, который уже открыт, меняется только по кнопке «Перевести подписи».
    /// Название товара и «/Кг», «Кг» печатают сами весы своим шрифтом: их язык отсюда не меняется (об этом сказано в окне).</summary>
    internal async Task LanguageDialog()
    {
        var choice = _view.Hub.LabelLanguage;
        var body = Ui.Col(10, Ui.Text("На каком языке печатать «Упаковано», «Время», «ИТОГО, сом» и другие подписи на бумаге."));
        foreach (var code in new[] { LabelLang.Auto }.Concat(LabelLang.Codes))
        {
            var r = new RadioButton
            {
                GroupName = "rongta-label-language",
                Content = code == LabelLang.Auto ? Loc.T("Как в кассе") + ": " + LabelLang.Title(Loc.KassaLanguage()) : LabelLang.Title(code),
                IsChecked = code == choice,
            };
            var chosen = code;
            r.Click += (_, _) => choice = chosen;
            body.Children.Add(r);
        }
        body.Children.Add(Ui.Text("Название товара и «/Кг», «Кг» печатают сами весы своим шрифтом: их язык не меняется. В названии буквы, которых нет в памяти весов, заменяются на похожие (ş на s, ü на u, ү на у).", "soft"));
        body.Children.Add(Ui.Text("Сохранённые макеты сами не переписываются. Чтобы перевести подписи в открытом макете, выберите «Выбрать и перевести подписи»; потом можно «Отменить».", "soft"));
        var answer = await _view.Ask("Язык этикетки", body, 520, "Отмена", "Только выбрать язык", "Выбрать и перевести подписи");
        if (answer < 1)
            return;
        _view.Hub.LabelLanguage = choice;
        if (answer == 2)
        {
            var n = Document.Relabel();
            _view.Toast(n == 0 ? Loc.T("Подписи уже на этом языке") : Loc.F("Переведено подписей: {0}", n), n == 0 ? null : "Отменить", n == 0 ? null : Document.Undo);
        }
        Show();
        _canvas.Rebuild(); // образец «Бананы» тоже на языке этикетки
    }

    internal async Task TemplatesDialog()
    {
        var list = new WrapPanel();
        var name = new TextBox { Watermark = Loc.T("Название, чтобы сохранить мой макет"), Classes = { "rg" } };
        void Fill()
        {
            list.Children.Clear();
            foreach (var (path, title) in _view.Hub.Labels())
                try
                {
                    Card(title, LabelProject.FromJson(File.ReadAllText(path)), path);
                }
                catch (Exception e) when (e is RongtaException or System.Text.Json.JsonException)
                {
                    // чужой или битый файл в папке макетов: пропускаем
                }
            // Маленькой бумаге подходит одна расстановка, четыре одинаковые карточки не показываем.
            var choice = Document.Project is { W: 448, H: >= 296 } ? LabelDocument.Templates.Count : 1;
            for (var i = 0; i < choice; i++)
                Card(choice == 1 ? "Готовый под этот размер" : LabelDocument.Templates[i], LabelDocument.Fresh(i, Document.Project.W, Document.Project.H), null);
        }
        void Card(string title, LabelProject p, string? path)
        {
            var view = new LabelCanvas { Document = new LabelDocument(p) { Sample = Document.Sample }, Width = 210, Height = 150, IsHitTestVisible = false, Focusable = false };
            var b = Ui.Button("", () =>
            {
                Document.Open(p);
                _view.Toast(Loc.F("Открыт макет «{0}»", Loc.T(title)), "Отменить", Document.Undo);
            });
            b.Content = Ui.Col(8, view, Ui.Text(title));
            b.Padding = new Thickness(10);
            var cell = Ui.Col(4, b);
            cell.Margin = new Thickness(0, 0, 10, 10);
            if (path is not null)
                cell.Children.Add(Ui.Button("Удалить", () =>
                {
                    ScaleHub.Hide(path);
                    Fill();
                    _view.Toast("Макет удалён", "Вернуть", () => ScaleHub.Unhide(path));
                }, "wide del"));
            list.Children.Add(cell);
        }
        Fill();
        var save = Ui.Button("Сохранить", () =>
        {
            try
            {
                _view.Hub.SaveLabel(name.Text ?? "", Document.Project);
                name.Text = "";
                Fill();
            }
            catch (RongtaException e)
            {
                Motion.Shake(name);
                _view.Toast(e.Message);
            }
        });
        await _view.Ask("Макеты", Ui.Col(14, Ui.Columns("*,8,Auto", name, new Panel(), save), list), 760, "Готово");
    }

    private async void Send() => await SendLabel();

    private async Task<bool> SendLabel()
    {
        if (Document.Problems().Any(p => p.Blocks))
        {
            Motion.Shake(_notes);
            _view.Toast("Сначала исправьте красное под этикеткой");
            return false;
        }
        var label = Document.ToScale(); // рисуем здесь, в фон уходят готовые байты
        var json = Document.Project.ToJson();
        if (!await _view.Work(_send, "Отправляю", p => _view.Hub.SendLabelAsync(label, p)))
            return false;
        _onScale = json;
        _view.Toast("Этикетка на весах", "Пробная печать", () => _ = TestPrint());
        return true;
    }

    private async Task TestPrint()
    {
        if (_onScale != Document.Project.ToJson())
        {
            var r = await _view.Ask("Макет ещё не на весах", "Весы напечатают прежнюю этикетку, пока не отправите новую.", "Печатать прежнюю", "Отправить новую");
            if (r < 0 || r == 1 && !await SendLabel())
                return;
        }
        var key = Array.FindIndex(_view.Hub.Keys, k => k != 0);
        if (key < 0)
        {
            await _view.Ask("Нет кнопки", "Ни на одной кнопке весов нет товара. Поставьте товар на кнопку на странице «Товары».", "Понятно");
            return;
        }
        var g = _view.Hub.Goods.FirstOrDefault(i => i.Lf == _view.Hub.Keys[key]);
        await _view.Ask("Пробная печать", Ui.Col(10, Ui.Text("1. Положите что-нибудь на весы."), Ui.Raw(Loc.F("2. Нажмите на весах кнопку {0}: «{1}».", key + 1, g?.Name ?? "")), Ui.Text("3. Нажмите на весах кнопку печати."),
            Ui.Text("По сети такие весы этикетку не печатают, только с кнопки.", "soft")), 460, "Готово");
    }
}
