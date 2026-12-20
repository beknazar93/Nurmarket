using System.Net;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Rongta.Scales;

namespace Rongta.Editor;

/// <summary>Найти весы, узнать поколение, живой вес, копии.</summary>
internal sealed class ScalesPage : UserControl
{
    private readonly RongtaEditorView _view;
    private readonly StackPanel _found = Ui.Col(8), _copies = Ui.Col(6);
    private readonly TextBlock _name = Ui.Text("Весы не выбраны", "title"), _about = Ui.Text("Найдите весы слева или впишите их адрес.", "soft"), _weight = Ui.Text("", "weight");
    private readonly TextBox _address;
    private readonly Button _connect, _scan;
    private readonly StackPanel _more;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly List<RongtaSimulator> _simulators = new();
    private CancellationTokenSource? _scanStop;
    private bool _asking;

    public ScalesPage(RongtaEditorView view)
    {
        _view = view;
        _address = new TextBox { Text = view.Hub.LastAddress ?? "", Watermark = "192.168.1.87", Classes = { "rg" } };
        _connect = Ui.Button("Подключить", Connect, "go");
        _scan = Ui.Button("Найти весы", Scan, "wide", "search");
        var left = Ui.Col(16, Ui.Text("Подключение", "head"), _scan, _found, Ui.Labeled("Адрес весов", Ui.Columns("*,8,Auto", _address, new Panel(), _connect)),
            Ui.Text("Адрес написан в меню весов, раздел сети. Компьютер и весы должны быть в одной сети.", "soft"));
        if (view.Hub.Options.ShowSimulators)
            left.Children.Add(Ui.Col(8, Ui.Text("Весов под рукой нет", "head"), Ui.Text("Учебные весы живут внутри программы и говорят на настоящем языке весов.", "soft"),
                Ui.Button("Учебные весы, новые", () => _ = Simulate(RongtaGeneration.V2), "wide"), Ui.Button("Учебные весы, старые", () => _ = Simulate(RongtaGeneration.V1), "wide")));
        Button reload = null!, copy = null!;
        reload = Ui.Button("Прочитать заново", async () => await _view.Work(reload, "Читаю", _ => _view.Hub.ReloadAsync()));
        copy = Ui.Button("Сохранить копию", async () =>
        {
            if (await _view.Work(copy, "Сохраняю", _ => _view.Hub.BackupAsync()))
                _view.Toast("Копия сохранена");
            ShowCopies();
        });
        _more = Ui.Col(16, _weight, Ui.Row(8, reload, copy), new Border { Classes = { "line" } }, Ui.Text("Копии весов", "head"),
            Ui.Text("Копия снимается сама перед каждой отправкой: товары, кнопки, настройки и этикетка. Вернуть из копии можно цены, кнопки, настройки и этикетку.", "soft"), _copies);
        _more.IsVisible = false;
        Content = Ui.Columns("340,12,*", Ui.Panel(Ui.Scroll(left)), new Panel(), Ui.Panel(Ui.Scroll(Ui.Col(6, _name, _about, _more))));
        view.Hub.Loaded += () => Dispatcher.UIThread.Post(Show);
        _timer.Tick += async (_, _) => await Weigh();
        AttachedToVisualTree += (_, _) =>
        {
            Show();
            _timer.Start();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            // Страницу не видно: весы не дёргаем.
            _timer.Stop();
            _scanStop?.Cancel();
        };
    }

    private void Show()
    {
        if (_view.Hub.Device is not { } d)
            return;
        _name.Text = Loc.T(d.Title);
        _about.Text = d.Address.Address + ", " + Loc.T(d.Firmware) + ". " + Loc.T(d.Generation switch
        {
            RongtaGeneration.V2 => "Настраиваются этикетка, цены, кнопки и настройки. Товары касса на весах не добавляет и не удаляет.",
            RongtaGeneration.V1 => "Здесь можно посмотреть товары. Отправлять их на такие весы касса уже умеет сама.",
            _ => "Таких весов модуль не знает и ничего на них не пишет.",
        });
        _more.IsVisible = d.Can.HasFlag(RongtaCan.Weight);
        ShowCopies();
    }

    private async Task Weigh()
    {
        // Прошлый вопрос ещё без ответа: новый не задаём, иначе очередь растёт.
        if (_asking || !_view.Hub.Online || !_view.Hub.Can(RongtaCan.Weight))
            return;
        _asking = true;
        try
        {
            var w = await Task.Run(() => _view.Hub.WeightAsync());
            _weight.Text = w.Kg is { } kg ? kg.ToString("0.000").Replace('.', ',') + " " + Loc.T("кг") : Loc.T("Вес не читается");
        }
        catch (RongtaException)
        {
            _weight.Text = Loc.T("Нет связи");
        }
        finally
        {
            _asking = false;
        }
    }

    private async void Connect()
    {
        if (!IPAddress.TryParse(_address.Text?.Trim(), out var ip))
        {
            Motion.Shake(_address);
            _address.Focus();
            _view.Toast("Адрес выглядит так: 192.168.1.87");
            return;
        }
        await ConnectTo(_connect, new IPEndPoint(ip, RongtaWire.Port));
    }

    private async Task ConnectTo(Button b, IPEndPoint at)
    {
        if (await _view.Work(b, "Подключаю", _ => _view.Hub.ConnectAsync(at)))
            _view.Toast("Весы подключены");
    }

    private async void Scan()
    {
        _found.Children.Clear();
        using var stop = _scanStop = new CancellationTokenSource();
        var any = false;
        // Найденное показываем сразу, не дожидаясь конца поиска.
        var found = new Progress<RongtaDevice>(d =>
        {
            any = true;
            Button b = null!;
            b = Ui.Button(d.Address.Address + "\n" + Loc.T(d.Title), async () => await ConnectTo(b, d.Address), "wide start");
            _found.Children.Add(b);
            Motion.Enter(b);
        });
        if (await _view.Work(_scan, "Ищу", async _ =>
            {
                try
                {
                    await RongtaDetector.ScanAsync(found, stop.Token);
                }
                catch (OperationCanceledException)
                {
                    // ушли со страницы
                }
            }) && !stop.IsCancellationRequested)
        {
            await Task.Delay(50); // последние находки доходят через очередь экрана
            if (!any)
                _found.Children.Add(Ui.Text("Весы не нашлись. Проверьте кабель или впишите адрес ниже.", "soft"));
        }
        _scanStop = null;
    }

    internal async Task Simulate(RongtaGeneration g)
    {
        var sim = new RongtaSimulator(g);
        _simulators.Add(sim);
        if (g == RongtaGeneration.V2)
        {
            string[] names = { "Помидоры", "Огурцы", "Бананы", "Яблоки Голден", "Картофель", "Морковь", "Лук репчатый", "Капуста", "Мандарины", "Виноград", "Сыр Голландский", "Колбаса докторская" };
            sim.Fill(Enumerable.Range(1, 3000).Select(i => new RongtaItem
            {
                Name = i <= names.Length ? names[i - 1] : names[i % names.Length] + " " + i, Lf = i, Code = i, Price = 40 + i * 7 % 600, ShelfLifeDays = i % 15,
            }).ToList());
        }
        try
        {
            await Task.Run(() => _view.Hub.ConnectAsync(sim.Address));
        }
        catch (RongtaException e)
        {
            await _view.Ask("Не получилось", e.Message, "Понятно");
        }
    }

    private void ShowCopies()
    {
        _copies.Children.Clear();
        var all = _view.Hub.Backups();
        if (all.Count == 0)
            _copies.Children.Add(Ui.Text("Копий пока нет.", "soft"));
        foreach (var f in all.Take(12))
        {
            Button back = null!;
            back = Ui.Button("Вернуть", async () =>
            {
                if (await _view.Ask("Вернуть копию?", $"{Loc.T("Вернутся цены, кнопки, настройки и этикетка как было")} {f.Taken:dd.MM.yyyy HH:mm}. {Loc.T("Товары на весах не удаляются и не добавляются. То, что на весах сейчас, тоже сохранится копией.")}", "Отмена", "Вернуть") != 1)
                    return;
                if (await _view.Work(back, "Возвращаю", _ => _view.Hub.RestoreFromCopyAsync(f)))
                    _view.Toast("Весы вернулись к копии");
            });
            var del = Ui.Button("", () =>
            {
                ScaleHub.Hide(f.Path);
                ShowCopies();
                _view.Toast("Копия удалена", "Вернуть", () =>
                {
                    ScaleHub.Unhide(f.Path);
                    ShowCopies();
                });
            }, "plain del", "trash").Tip("Удалить копию");
            var t = Ui.Raw($"{f.Taken:dd.MM.yyyy HH:mm}, {Loc.T("товаров")}: {f.Goods}");
            t.VerticalAlignment = VerticalAlignment.Center;
            _copies.Children.Add(Ui.Columns("*,Auto,Auto", t, back, del));
        }
    }
}
