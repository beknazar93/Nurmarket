using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 (1.18.2, задача 2 «Акт списания из нескольких товаров одним документом»; раньше бой, просрочку и подарки списывали по одному товару):
/// товары добавляются поиском или сканером, у каждого своё количество, причина и комментарий — на весь акт, внизу итог. Проводит <see cref="WriteOffAct"/>.
/// Открывается из вкладки «Списание» склада; одиночное списание там осталось как было. Закрыли без проведения — строки сохраняются до выхода из программы.
/// Окно собрано в коде и на Android-оболочке работает слоем.</summary>
public sealed class WriteOffActWindow : Window
{
    public static string ButtonText => Tr.T("Акт из нескольких товаров", "Бир нече товардан акт", "Multi-product document", "Çok ürünlü belge", "Bir nechta mahsulotli akt");
    private static string PostText => Tr.T("Провести акт", "Актыны өткөрүү", "Post document", "Belgeyi işle", "Aktni o'tkazish");

    private sealed class Line(CatalogProductTileVm product)
    {
        public CatalogProductTileVm Product { get; } = product;
        public string Quantity = "1";
        public TextBox? Box;
        public TextBlock? Sum;
    }

    // Черновик на время работы программы: случайный Esc не теряет набранные строки, а повтор после обрыва связи идёт тем же составом.
    private static List<(string Id, string Quantity)> _draft = [];
    private static int _draftReason;
    private static string _draftComment = "";

    private readonly List<Line> _lines = [];
    private readonly ModalShell _shell;
    private readonly StackPanel _body = new() { Spacing = 10 };
    private readonly TextBox _search;
    private readonly WrapPanel _results = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly List<RadioButton> _reasons = [];
    private readonly TextBox _comment;
    private readonly TextBlock _total = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error;
    private readonly Button _post;
    private bool _posted;

    /// <summary>Акт проведён.</summary>
    public bool Posted => _posted;

    /// <summary>Товары проведённого акта — склад убирает такой же товар из формы одиночного списания.</summary>
    public IReadOnlyList<string> PostedIds { get; private set; } = [];

    /// <summary>Последнее проведение — проверки ждут его.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>Вопрос перед проведением (в тестах подменяется).</summary>
    public Func<string, Task<bool>>? ConfirmOverride { get; set; }

    public static void ForgetDraft()
    {
        _draft = [];
        _draftReason = 0;
        _draftComment = "";
    }

    public WriteOffActWindow(CatalogProductTileVm? first = null, double firstQuantity = 1)
    {
        Title = Tr.T("Акт списания", "Эсептен чыгаруу актысы", "Write-off document", "Düşüm belgesi", "Hisobdan chiqarish akti");
        SectionCards.AsModal(this, 912);
        _search = SectionCards.Field(new TextBox
        {
            Name = "ActSearchBox",
            Watermark = Tr.T("Штрихкод или название товара — добавить в акт", "Штрихкод же товардын аталышы — актыга кошуу", "Barcode or product name — add to the document",
                "Barkod veya ürün adı — belgeye ekle", "Shtrix-kod yoki mahsulot nomi — aktga qo'shish"),
        });
        _search.InnerRightContent = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(_search, size: 36); // 2026-12-13: камера — в поле скана (код + Enter)
        _search.TextChanged += (_, _) => ShowResults();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            Submit();
        };

        var reasonLabel = new TextBlock { Text = Tr.T("Причина", "Себеби", "Reason", "Neden", "Sabab"), FontSize = 13, FontWeight = FontWeight.SemiBold };
        var reasonPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var reason in WarehouseViewModel.WriteOffReasons)
        {
            var radio = new RadioButton { GroupName = "writeoff-act-reason", Content = reason, Margin = new Thickness(0, 0, 8, 8), MinHeight = 44 };
            radio.Classes.Add("modal-seg");
            radio.IsCheckedChanged += (_, _) => Recount();
            _reasons.Add(radio);
            reasonPanel.Children.Add(radio);
        }
        _reasons[Math.Clamp(_draftReason, 0, _reasons.Count - 1)].IsChecked = true;

        _comment = SectionCards.Field(new TextBox
        {
            Name = "ActCommentBox",
            MaxLength = WriteOffAct.MaxComment,
            Text = _draftComment,
            Watermark = Tr.T("Комментарий (необязательно)", "Комментарий (милдеттүү эмес)", "Comment (optional)", "Açıklama (isteğe bağlı)", "Izoh (ixtiyoriy)"),
        });
        _error = SectionCards.ErrorText(this);
        // 2026-12-04 (живая проверка): текст в полях акта прижимался к верхней рамке.
        _search.VerticalContentAlignment = _comment.VerticalContentAlignment = VerticalAlignment.Center;

        _body.Children.Add(_search);
        _body.Children.Add(_results);
        _body.Children.Add(_rows);
        _body.Children.Add(reasonLabel);
        _body.Children.Add(reasonPanel);
        _body.Children.Add(_comment);
        _body.Children.Add(_error);

        var close = SectionCards.Cancel(Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => Close();
        _post = SectionCards.Primary(PostText);
        _post.Name = "ActPostButton";
        _post.Click += (_, _) => Pending = PostAsync();
        _total.Bind(TextBlock.ForegroundProperty, _total.GetResourceObservable("BrushText"));
        _shell = SectionCards.Shell(Title!, Tr.T("Все товары уйдут на сервер одним документом: одна причина, у каждого своё количество.",
                "Бардык товарлар серверге бир документ менен кетет: себеби бирөө, ар биринин саны өзүнчө.",
                "All products go to the server as one document: one reason, own quantity for each.",
                "Tüm ürünler sunucuya tek belge olarak gider: tek neden, her birinin kendi miktarı.",
                "Barcha mahsulotlar serverga bitta hujjat bo'lib ketadi: sabab bitta, miqdor har biriniki."), _body, SectionCards.Buttons(close, _post), _total);
        _shell.InitialFocus = _search;
        Content = _shell;

        foreach (var (id, quantity) in _draft)
            if (ProductActions.Find(id) is { } kept)
                _lines.Add(new Line(kept) { Quantity = quantity });
        if (first is not null && _lines.All(l => !Same(l.Product, first)))
            _lines.Add(new Line(first) { Quantity = Format(firstQuantity > 0 ? firstQuantity : 1) });
        RenderRows();
        Closed += (_, _) => KeepDraft();
    }

    private static bool Same(CatalogProductTileVm a, CatalogProductTileVm b) => string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);

    private static string Format(double value) => value.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU"));

    private static double? Parse(string? text) =>
        double.TryParse((text ?? "").Trim().Replace(" ", "").Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

    private static string Money(double v) => v.ToString("N2", CultureInfo.GetCultureInfo("ru-RU")) + " " + Tr.T("сом", "сом", "som", "som", "so'm");

    private string ReasonText => _reasons.FirstOrDefault(r => r.IsChecked == true)?.Content as string ?? WarehouseViewModel.WriteOffReasons[0];

    private void ShowResults()
    {
        _results.Children.Clear();
        var found = new System.Collections.ObjectModel.ObservableCollection<CatalogProductTileVm>();
        WarehouseViewModel.ApplyNameSearch(_search.Text ?? "", found); // тот же поиск, что на вкладке «Списание»
        foreach (var product in found)
        {
            var chip = new Button
            {
                Content = new TextBlock { Text = product.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380 },
                Margin = new Thickness(0, 0, 8, 8), MinHeight = 44, Tag = product,
            };
            chip.Classes.Add("modal-chip");
            ToolTip.SetTip(chip, product.Title);
            Avalonia.Automation.AutomationProperties.SetName(chip, product.Title);
            chip.Click += (_, _) => Add(product, null);
            _results.Children.Add(chip);
        }
    }

    /// <summary>Enter в поиске (так заканчивает сканер): весовая этикетка — товар с весом из неё; точный код — товар; для названия — первая подсказка.</summary>
    private void Submit()
    {
        var text = (_search.Text ?? "").Trim();
        if (text.Length == 0)
            return;
        var code = ProductCodeLookup.Normalize(text);
        var looksLikeCode = WarehouseViewModel.LooksLikeCode(text);
        if (looksLikeCode && ProductCodeLookup.FindWeightLabel(code) is { Product: { } weighed, Quantity: > 0 } label)
        {
            Add(weighed, label.Quantity);
            return;
        }

        var exact = looksLikeCode ? ProductCodeLookup.FindLocal(code)?.Product : null;
        var digitsOnly = code.Length >= 6 && code.All(char.IsDigit);
        var pick = exact ?? (digitsOnly ? null : (_results.Children.FirstOrDefault() as Button)?.Tag as CatalogProductTileVm);
        if (pick is not null)
        {
            Add(pick, null);
            return;
        }

        SectionCards.ShowError(_error, Tr.T("Товар не найден в каталоге кассы.", "Товар кассанын каталогунан табылган жок.", "The product was not found in the till catalog.",
            "Ürün kasa kataloğunda bulunamadı.", "Mahsulot kassa katalogida topilmadi."));
        _search.SelectAll();
    }

    /// <summary>Добавить товар; повторный выбор прибавляет 1 (весовой без этикетки — только ставит курсор в количество).</summary>
    private void Add(CatalogProductTileVm product, double? weight)
    {
        SectionCards.ShowError(_error, null);
        var line = _lines.FirstOrDefault(l => Same(l.Product, product));
        var focusQuantity = false;
        if (line is null)
        {
            if (_lines.Count >= WriteOffAct.MaxLines)
            {
                SectionCards.ShowError(_error, Tr.T($"В одном акте не больше {WriteOffAct.MaxLines} товаров.", $"Бир актыда {WriteOffAct.MaxLines} товардан ашпашы керек.",
                    $"No more than {WriteOffAct.MaxLines} products in one document.", $"Bir belgede en fazla {WriteOffAct.MaxLines} ürün olabilir.", $"Bitta aktda {WriteOffAct.MaxLines} tadan ko'p mahsulot bo'lmaydi."));
                return;
            }
            line = new Line(product);
            if (weight is { } w)
                line.Quantity = Format(w);
            else if (product.MustWeigh)
                focusQuantity = true;
            _lines.Add(line);
        }
        else if (weight is { } more)
            line.Quantity = Format((Parse(line.Quantity) ?? 0) + more);
        else if (!product.MustWeigh)
            line.Quantity = Format((Parse(line.Quantity) ?? 0) + 1);
        else
            focusQuantity = true;

        _search.Text = "";
        RenderRows();
        if (focusQuantity && line.Box is { } box)
        {
            box.Focus();
            box.SelectAll();
        }
        else
            _search.Focus();
    }

    private void RenderRows()
    {
        _rows.Children.Clear();
        if (_lines.Count == 0)
        {
            var empty = SectionCards.Empty(this, Tr.T("В акте пока пусто. Отсканируйте товар или найдите его по названию.",
                "Акт азырынча бош. Товарды сканерлеңиз же аталышы боюнча табыңыз.", "The document is empty. Scan a product or find it by name.",
                "Belge boş. Bir ürün okutun veya adıyla bulun.", "Akt hozircha bo'sh. Mahsulotni skanerlang yoki nomi bo'yicha toping."));
            empty.Margin = new Thickness(24, 16);
            _rows.Children.Add(empty);
        }

        foreach (var line in _lines)
            _rows.Children.Add(Row(line));
        Recount();
    }

    private Control Row(Line line)
    {
        var product = line.Product;
        var name = new ThemedText("NurFontBody") { Text = product.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        name.Bind(TextBlock.ForegroundProperty, name.GetResourceObservable("BrushText"));
        var stock = new TextBlock
        {
            Text = Tr.T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq") + ": " + ProductActions.QtyWithUnit(product.Quantity, product.Unit, product.MustWeigh),
            FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        stock.Bind(TextBlock.ForegroundProperty, stock.GetResourceObservable("BrushTextSoft"));

        var box = SectionCards.Field(new TextBox { Text = line.Quantity, Width = 104, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center });
        box.Classes.Add("digits");
        box.Tag = "act-quantity";
        Avalonia.Automation.AutomationProperties.SetName(box, Tr.T("Количество", "Саны", "Quantity", "Miktar", "Miqdor") + " — " + product.Title);
        // свойство, а не TextChanged: то событие приходит позже, и количество могло не попасть в черновик или в акт
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty)
                return;
            line.Quantity = box.Text ?? "";
            Recount();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            _search.Focus();
        };
        line.Box = box;

        var sum = new TextBlock { Width = 128, FontSize = 13, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        sum.Classes.Add("num");
        sum.Bind(TextBlock.ForegroundProperty, sum.GetResourceObservable("BrushText"));
        line.Sum = sum;

        var removeText = Tr.T("Убрать строку", "Сапты алып салуу", "Remove line", "Satırı kaldır", "Qatorni olib tashlash");
        var remove = new Button { Content = "✕", Width = 44, Height = 44, MinWidth = 44, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Tag = "act-remove" };
        remove.Classes.Add("modal-secondary");
        ToolTip.SetTip(remove, removeText);
        Avalonia.Automation.AutomationProperties.SetName(remove, removeText + " — " + product.Title);
        remove.Click += (_, _) =>
        {
            _lines.Remove(line);
            RenderRows();
            _search.Focus();
        };

        box.Margin = sum.Margin = remove.Margin = new Thickness(12, 0, 0, 0);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
        grid.Children.Add(new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { name, stock } });
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        Grid.SetColumn(sum, 2);
        grid.Children.Add(sum);
        Grid.SetColumn(remove, 3);
        grid.Children.Add(remove);
        return SectionCards.Group(this, grid);
    }

    private (int Count, double Quantity, double Cost) Totals()
    {
        var quantity = 0.0;
        var cost = 0.0;
        foreach (var line in _lines)
        {
            var q = Parse(line.Quantity) ?? 0;
            var sum = q * WriteOffAct.UnitCost(line.Product);
            quantity += q;
            cost += sum;
            if (line.Sum is not null)
                line.Sum.Text = q > 0 ? Money(sum) : "—";
        }
        return (_lines.Count, quantity, cost);
    }

    private void Recount()
    {
        if (_post is null)
            return; // причины отмечаются раньше, чем собраны кнопки
        var (count, quantity, cost) = Totals();
        _total.Text = Tr.T($"Товаров: {count} · всего {Format(quantity)} · по закупке {Money(cost)}", $"Товар: {count} · бардыгы {Format(quantity)} · сатып алуу баасы {Money(cost)}",
            $"Products: {count} · total {Format(quantity)} · at cost {Money(cost)}", $"Ürün: {count} · toplam {Format(quantity)} · alış {Money(cost)}",
            $"Mahsulot: {count} · jami {Format(quantity)} · xarid narxida {Money(cost)}");
        _post.IsEnabled = count > 0;
    }

    private async Task PostAsync()
    {
        if (_shell.IsBusy)
            return;
        // Право проверяется и здесь: пока окно открыто, на кассе мог смениться сотрудник.
        if (App.AppHost?.Services.GetService<IPermissionService>() is { } permissions && !permissions.HasPermission(PosPermissions.EditProducts))
        {
            SectionCards.ShowError(_error, WarehouseWindow.NoEditRightText);
            return;
        }

        var items = new List<WriteOffAct.Item>();
        foreach (var line in _lines)
        {
            if (Parse(line.Quantity) is not { } q)
            {
                SectionCards.ShowError(_error, Tr.T($"Укажите количество у «{line.Product.Title}».", $"«{line.Product.Title}» санын көрсөтүңүз.", $"Enter the quantity for “{line.Product.Title}”.",
                    $"«{line.Product.Title}» için miktar girin.", $"«{line.Product.Title}» uchun miqdorni kiriting."), line.Box);
                return;
            }
            items.Add(new WriteOffAct.Item(line.Product.Id, q));
        }
        if (items.Count == 0 || !_shell.TryBeginBusy())
            return;
        try
        {
            SectionCards.ShowError(_error, null);
            var reason = ReasonText;
            var (count, quantity, cost) = Totals();
            // 2026-12-04 (живая проверка): было «Списать 2 товаров».
            var question = Tr.T($"Списать {count} {Tr.Plural(count, "товар", "товара", "товаров")}, всего {Format(quantity)}, по закупке {Money(cost)}? Причина: {reason}. Остаток уменьшится сразу, отменить акт нельзя.",
                $"{count} товар эсептен чыгарылсынбы, бардыгы {Format(quantity)}, сатып алуу баасы {Money(cost)}? Себеби: {reason}. Калдык дароо азаят, актыны жокко чыгарууга болбойт.",
                $"Write off {count} {Tr.PluralEn(count, "product", "products")}, total {Format(quantity)}, at cost {Money(cost)}? Reason: {reason}. Stock drops at once and the document cannot be undone.",
                $"{count} ürün düşülsün mü, toplam {Format(quantity)}, alış {Money(cost)}? Neden: {reason}. Stok hemen düşer, belge geri alınamaz.",
                $"{count} mahsulot hisobdan chiqarilsinmi, jami {Format(quantity)}, xarid narxida {Money(cost)}? Sabab: {reason}. Qoldiq darhol kamayadi, aktni bekor qilib bo'lmaydi.");
            var confirmed = ConfirmOverride is not null
                ? await ConfirmOverride(question).ConfigureAwait(true)
                : await PosConfirmDialog.ShowModalAsync(this, Tr.T("Провести акт списания?", "Эсептен чыгаруу актысы өткөрүлсүнбү?", "Post the write-off document?", "Düşüm belgesi işlensin mi?", "Hisobdan chiqarish akti o'tkazilsinmi?"),
                    question, PostText, Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), PosConfirmAccent.Primary, enterCancels: true).ConfigureAwait(true);
            if (!confirmed)
                return;

            _body.IsEnabled = false;
            _post.Content = Tr.T("Проводим…", "Өткөрүлүүдө…", "Posting…", "İşleniyor…", "O'tkazilmoqda…");
            WriteOffAct.Result result;
            using (NurMarketApiClient.Foreground())
            {
                // Чтение остатков и создание документа — не дольше полутора минут; само «провести» не отменяется.
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                result = await WriteOffAct.PostAsync(items, WarehouseViewModel.WriteOffReasonForServer(reason), reason, _comment.Text, PosApp.CurrentUserDisplayName, limit.Token).ConfigureAwait(true);
            }

            if (!result.Ok)
            {
                SectionCards.ShowError(_error, result.Message);
                _error.BringIntoView();
                return;
            }

            _posted = true;
            PostedIds = items.Select(i => i.ProductId).ToList();
            _lines.Clear();
            _comment.Text = "";
            ForgetDraft();
            SuccessToast.Show(result.Message + " " + Tr.T("По закупке", "Сатып алуу баасы", "At cost", "Alış", "Xarid narxida") + ": " + Money(result.Cost));
            _shell.EndBusy();
            Close();
        }
        finally
        {
            _shell.EndBusy();
            _body.IsEnabled = true;
            _post.Content = PostText;
        }
    }

    private void KeepDraft()
    {
        if (_posted)
            return;
        _draft = _lines.Select(l => (l.Product.Id, l.Quantity)).ToList();
        _draftReason = Math.Max(0, _reasons.FindIndex(r => r.IsChecked == true));
        _draftComment = _comment.Text ?? "";
    }
}
