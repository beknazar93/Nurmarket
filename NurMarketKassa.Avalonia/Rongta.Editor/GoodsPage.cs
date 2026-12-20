using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Rongta.Scales;

namespace Rongta.Editor;

/// <summary>Товары. ListBox держит на экране только видимые строки, поэтому 3000 товаров листаются как 30.
/// 2026-12-19, ЗАПРЕТ ВЛАДЕЛЬЦА «на весах ничего не стирать»: здесь меняются только цены и кнопки у товаров, которые уже есть на весах. «Новый товар», «Удалить товар»,
/// правка названия и срока годности (они требовали очистки всего списка на весах) убраны; «Взять из кассы» тоже ничего не добавляет и не убирает — берёт цены.</summary>
internal sealed class GoodsPage : UserControl
{
    private readonly RongtaEditorView _view;
    private readonly ListBox _list;
    private readonly TextBox _search = new() { Watermark = Loc.T("Название или код"), Classes = { "rg" } };
    private readonly TextBlock _count = Ui.Text("", "soft");
    private readonly ContentControl _edit = new();
    private readonly Button _send;
    private int? _editing;
    private bool _showing;
    private Dictionary<int, RongtaItem> _goods = new();
    private int[] _keys = new int[RongtaV2Session.KeyCount];

    public GoodsPage(RongtaEditorView view)
    {
        _view = view;
        _list = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<RongtaItem>((_, _) =>
            {
                // Строка одна на всех: при прокрутке меняются только привязки, новые элементы не создаются.
                TextBlock Cell(string path, string cls, string? format = null) => new()
                {
                    Classes = { cls }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    [!TextBlock.TextProperty] = new Avalonia.Data.Binding(path) { StringFormat = format, ConverterCulture = CultureInfo.GetCultureInfo("ru-RU") },
                };
                return Ui.Columns("70,*,110", Cell(nameof(RongtaItem.Lf), "soft"), Cell(nameof(RongtaItem.Name), "body"), Cell(nameof(RongtaItem.Price), "num", "{0:0.00}"));
            }, supportsRecycling: true),
        };
        _list.SelectionChanged += (_, _) =>
        {
            if (!_showing)
                ShowEdit();
        };
        _send = Ui.Button("Отправить на весы", Send, "go", "send");
        var bar = Ui.Row(8);
        if (view.Hub.Options.LoadCatalog is { } load)
        {
            Button take = null!;
            take = Ui.Button("Взять цены из кассы", async () =>
            {
                IReadOnlyList<RongtaItem> all = Array.Empty<RongtaItem>();
                if (!await _view.Work(take, "Беру", async _ => all = await load(CancellationToken.None)))
                    return;
                // 2026-12-19: берём только цены и только у товаров, которые уже есть на весах (по коду). Чего на весах нет, того не добавляем; чего в кассе нет, того не трогаем.
                int taken = 0, missing = 0;
                foreach (var item in all.Where(i => i.Price > 0).GroupBy(i => i.Lf).Select(g => g.First()))
                {
                    if (!_goods.TryGetValue(item.Lf, out var now))
                        missing++;
                    else if (now.Price != item.Price)
                    {
                        _goods[item.Lf] = now with { Price = item.Price };
                        taken++;
                    }
                }
                Show();
                _view.Toast(Loc.T("Цен изменено") + ": " + taken + (missing > 0 ? ". " + Loc.T("Нет на весах, не добавлены") + ": " + missing : ""));
            });
            bar.Children.Add(take);
        }
        bar.Children.Add(_send);
        // Ищем, когда человек перестал печатать, а не на каждую букву.
        var typed = new Coalescer(TimeSpan.FromMilliseconds(150), Show);
        _search.TextChanged += (_, _) => typed.Touch();
        var top = Ui.Columns("*,12,Auto", _search, new Panel(), bar);
        top.Margin = new Thickness(0, 0, 0, 8);
        _count.Margin = new Thickness(0, 0, 0, 6);
        Content = Ui.Columns("*,12,300", Ui.Panel(Ui.Rows("Auto,Auto,*", top, _count, _list)), new Panel(), Ui.Panel(Ui.Scroll(_edit)));
        view.Hub.Loaded += () => Dispatcher.UIThread.Post(Reset);
        Reset();
    }

    private void Reset()
    {
        _goods = _view.Hub.Goods.ToDictionary(i => i.Lf);
        _keys = (int[])_view.Hub.Keys.Clone();
        _editing = null;
        Show();
    }

    private void Show()
    {
        var q = _search.Text?.Trim() ?? "";
        var keep = (_list.SelectedItem as RongtaItem)?.Lf;
        var rows = _goods.Values.Where(i => q.Length == 0 || i.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Lf.ToString().StartsWith(q)).OrderBy(i => i.Lf).ToList();
        _showing = true;
        _list.ItemsSource = rows; // один список целиком, а не по строке: одно обновление экрана
        _list.SelectedItem = rows.FirstOrDefault(i => i.Lf == keep);
        _showing = false;
        var d = Changed();
        _count.Text = rows.Count == 0 ? _goods.Count == 0 ? Loc.T("Товаров нет. Подключите весы.") : Loc.T("Ничего не нашлось.")
            : Loc.F("Показано: {0} из {1}", rows.Count, _goods.Count) + (d > 0 ? ". " + Loc.F("Изменено и не отправлено: {0}", d) : "");
        _send.IsVisible = _view.Hub.Can(RongtaCan.Prices);
        _send.IsEnabled = d > 0 && _goods.Count > 0;
        ShowEdit();
    }

    private int Changed()
    {
        var old = _view.Hub.Goods.ToDictionary(i => i.Lf);
        return _goods.Values.Count(i => !old.TryGetValue(i.Lf, out var o) || !ReferenceEquals(o, i) && o != i)
               + _keys.Where((k, n) => k != _view.Hub.Keys[n]).Count();
    }

    private void ShowEdit()
    {
        if (_list.SelectedItem is not RongtaItem i)
        {
            _editing = null;
            _edit.Content = Ui.Text("Нажмите на товар, чтобы поменять цену или кнопку.", "soft");
            return;
        }
        if (!_view.Hub.Can(RongtaCan.Prices))
        {
            _edit.Content = Ui.Col(10, Ui.Raw(i.Name, "head"), Ui.Raw($"{Loc.T("Код")} {i.Lf}, {Loc.T("цена")} {i.Price:0.00}, {Loc.T("срок")} {i.ShelfLifeDays} {Loc.T("дн.")}", "soft"));
            return;
        }
        // Тот же товар: поля не пересобираем, иначе под рукой пропадут курсор и нажатая кнопка.
        if (_editing == i.Lf)
            return;
        _editing = i.Lf;
        var key = Array.IndexOf(_keys, i.Lf) + 1;
        void Put(Func<RongtaItem, RongtaItem> change)
        {
            if (!_goods.TryGetValue(i.Lf, out var now))
                return;
            _goods[i.Lf] = change(now);
            // Поле теряет фокус посреди смены строки. Список обновляем, когда она закончится.
            Dispatcher.UIThread.Post(Show);
        }
        TextBox price = null!, keyBox = null!;
        price = Ui.Input(i.Price.ToString("0.00", CultureInfo.GetCultureInfo("ru-RU")), "", s =>
        {
            if (Ui.Money(s, out var v))
                Put(g => g with { Price = v });
            else
                Bad(price, "Цена должна быть числом, например 120,50");
        });
        keyBox = Ui.Input(key > 0 ? key.ToString() : "", "нет", s =>
        {
            var n = 0;
            if (s.Trim().Length > 0 && (!int.TryParse(s, out n) || n is < 1 or > RongtaV2Session.KeyCount))
            {
                Bad(keyBox, Loc.F("Номер кнопки от 1 до {0}", RongtaV2Session.KeyCount));
                return;
            }
            for (var k = 0; k < _keys.Length; k++)
                if (_keys[k] == i.Lf)
                    _keys[k] = 0;
            if (n > 0)
                _keys[n - 1] = i.Lf;
            Dispatcher.UIThread.Post(Show);
        });
        _edit.Content = Ui.Col(14, Ui.Raw(Loc.T("Товар") + " " + i.Lf, "head"),
            Ui.Labeled("Название", Ui.Raw(i.Name)),
            Ui.Labeled("Цена за кг, сом", price), Ui.Labeled("Срок годности, дней", Ui.Text(i.ShelfLifeDays.ToString())), Ui.Labeled("Кнопка на весах, номер", keyBox),
            Ui.Text("Название и срок годности меняются на самих весах. Товары касса на весах не добавляет и не удаляет.", "soft"));
    }

    private void Bad(Control field, string text)
    {
        Motion.Shake(field);
        _view.Toast(text);
    }

    private async void Send()
    {
        var old = _view.Hub.Goods.ToDictionary(i => i.Lf);
        // Цены: только у товаров, что уже на весах и чья цена поменялась. Кнопки: если поменялись. Весы не очищаются (запрет владельца).
        var prices = _goods.Values.Where(i => old.TryGetValue(i.Lf, out var o) && o.Price != i.Price).ToDictionary(i => i.Lf, i => i.Price);
        var keys = _keys.SequenceEqual(_view.Hub.Keys) ? null : (int[])_keys.Clone();
        var ok = await _view.Work(_send, "Отправляю", _ => _view.Hub.SendChangesAsync(prices, keys));
        if (!ok)
            return;
        Reset();
        _view.Toast("Цены и кнопки на весах");
    }
}
