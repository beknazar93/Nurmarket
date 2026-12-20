using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// 2026-12-20 (ТЗ «Мясной отдел», М1): окно набора («для плова»). Строки набора с весами; вес каждой правится кнопками − / + (0,1 кг для весовых, 1 шт для штучных) или руками; итог считается по текущим ценам каталога
/// и нигде не хранится. «В корзину» отдаёт вызывающему ОТДЕЛЬНЫЕ строки по каждому товару (<see cref="Result"/>) — не комплект, — со своими ценами и остатками; вызывающий кладёт их тем же путём, что ручной ввод веса
/// (<c>MainWindow.AddWeighedProductWithKnownWeightAsync</c>). Товар удалён из каталога — строка серым «нет в продаже», остальные кладутся. Окно собрано в коде, цвета и шрифты — токены темы, кнопки и поля ≥ 48 px.
/// </summary>
public sealed class MeatSetWindow : Window
{
    private readonly MeatSet _set;
    private readonly Func<string, MeatSetProduct?> _find;
    private readonly Dictionary<int, decimal> _quantities = new();
    private readonly List<RowState> _rows = new();
    private readonly StackPanel _rowsPanel = new() { Spacing = 8 };
    private readonly TextBlock _summary = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _summaryNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly Button _add;
    private readonly ScrollViewer _scroll;
    private readonly HashSet<int> _invalid = new(); // 2026-12-20: строки, где в поле не число/ноль/дробные штуки — «В корзину» выключена, пока не исправят
    private bool _syncing;

    private sealed class RowState
    {
        public required TextBox Qty { get; init; }
        public required TextBlock Total { get; init; }
        public required Button Minus { get; init; }
        public required Button Plus { get; init; }
        public required TextBlock? Warning { get; init; }
        public required TextBlock Error { get; init; }
        public required bool Weighed { get; init; }
    }

    /// <summary>Строки, которые ложатся в чек (товар найден; вес — как поправил кассир). Заполняется, когда окно закрыто кнопкой «В корзину».</summary>
    public IReadOnlyList<MeatCartLine> Result { get; private set; } = Array.Empty<MeatCartLine>();

    /// <summary>Нажали «Править наборы» — вызывающий откроет редактор и покажет это окно снова.</summary>
    public bool EditRequested { get; private set; }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public MeatSetWindow(MeatSet set, Func<string, MeatSetProduct?> find, bool canEdit)
    {
        _set = set;
        _find = find;
        Title = set.Name;
        SectionCards.AsModal(this, 720);

        Control content;
        if (set.Lines.Count == 0)
        {
            content = SectionCards.Empty(this, canEdit
                ? T("В наборе нет товаров. Нажмите «Править наборы» и добавьте их.", "Топтомдо товарлар жок. «Топтомдорду оңдоо» баскычын басып кошуңуз.",
                    "The set has no products. Press “Edit sets” and add some.", "Sette ürün yok. «Setleri düzenle»ye basıp ekleyin.", "To'plamda mahsulot yo'q. «To'plamlarni tahrirlash» tugmasini bosib qo'shing.")
                : T("В наборе нет товаров. Набор заводит владелец магазина.", "Топтомдо товарлар жок. Топтомду дүкөндүн ээси түзөт.",
                    "The set has no products. The shop owner creates sets.", "Sette ürün yok. Setleri mağaza sahibi oluşturur.", "To'plamda mahsulot yo'q. To'plamni do'kon egasi yaratadi."));
        }
        else
        {
            for (var i = 0; i < set.Lines.Count; i++)
                _rowsPanel.Children.Add(BuildRow(i));
            content = _rowsPanel;
        }

        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => Close(false);
        _add = SectionCards.Primary(T("В корзину", "Корзинага", "To cart", "Sepete", "Savatga"));
        // Enter не нажимает «В корзину»: сканер штрихкодов шлёт Enter в активное поле, и набор ушёл бы в чек случайно.
        _add.Click += (_, _) => Commit();

        var buttons = new List<Button>();
        if (canEdit)
        {
            var edit = SectionCards.Secondary(T("Править наборы", "Топтомдорду оңдоо", "Edit sets", "Setleri düzenle", "To'plamlarni tahrirlash"));
            edit.Click += (_, _) => { EditRequested = true; Close(false); };
            buttons.Add(edit);
        }
        buttons.Add(close);
        buttons.Add(_add);

        // 2026-12-20: итог — строкой сверху, кнопки — ниже и переносятся (три кнопки на ky/uz не помещались в 720 px рядом с итогом)
        var footer = new StackPanel { Spacing = 10 };
        _summary.Bind(TextBlock.ForegroundProperty, _summary.GetResourceObservable("BrushText"));
        footer.Children.Add(_summary);
        var btnRow = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; // у WrapPanel нет ItemSpacing — отступ у кнопок
        foreach (var b in buttons)
        {
            b.Margin = new Thickness(12, 0, 0, 8);
            btnRow.Children.Add(b);
        }
        footer.Children.Add(btnRow);

        // 2026-12-20: предел высоты списка уточняется по экрану при открытии (OnOpened) — на 1024×600 «В корзину» и «Отмена» должны быть видны; 460 — верхний предел для больших экранов.
        _scroll = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, MaxHeight = 460 };
        _summaryNote.Text = T("по ценам каталога (акции посчитает чек)", "каталог баасы боюнча (акцияларды чек эсептейт)", "at catalog prices (the receipt applies promotions)", "katalog fiyatlarıyla (kampanyaları fiş hesaplar)", "katalog narxlarida (aksiyalarni chek hisoblaydi)");
        _summaryNote.Bind(TextBlock.ForegroundProperty, _summaryNote.GetResourceObservable("BrushTextSoft"));
        footer.Children.Insert(1, _summaryNote);
        Content = SectionCards.Shell(Title!, T("Поправьте вес кнопками − / + и нажмите «В корзину»", "Салмакты − / + баскычтары менен оңдоп, «Корзинага» басыңыз",
            "Adjust the weight with − / + and press “To cart”", "Ağırlığı − / + ile ayarlayıp «Sepete»ye basın", "Og'irlikni − / + bilan to'g'rilab, «Savatga»ni bosing"), _scroll, footer);
        Refresh();
    }

    /// <summary>2026-12-20: высота списка по экрану — не выше 460, но так, чтобы подвал с кнопками остался на виду (на 1024×600 список прокручивается).</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        try
        {
            var screen = Screens.ScreenFromVisual(this) ?? Screens.Primary;
            if (screen is null)
                return;
            var available = screen.WorkingArea.Height / Math.Max(0.5, screen.Scaling);
            MaxHeight = Math.Max(240, available - 16);
            _scroll.MaxHeight = Math.Clamp(available - 340, 140, 460); // 340 — шапка, подпись, итог, две строки кнопок и поля оболочки
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // размеры экрана не узнали — остаётся прежний предел 460
        }
    }

    private Control BuildRow(int index)
    {
        var line = _set.Lines[index];
        var info = string.IsNullOrWhiteSpace(line.ProductId) ? null : _find(line.ProductId);
        var available = info is not null;
        var weighed = info?.IsWeighed ?? true;
        var name = info is not null && !string.IsNullOrWhiteSpace(info.Name) ? info.Name : line.Name;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), MinHeight = 48 };

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = new ThemedText("NurFontBody") { Text = name, TextWrapping = TextWrapping.Wrap };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable(available ? "BrushText" : "BrushTextSoft"));
        texts.Children.Add(title);
        TextBlock? warning = null;
        if (!available)
        {
            warning = new ThemedText("NurFontCaption") { Text = T("Нет в продаже — пропущен", "Сатууда жок — өткөрүлдү", "Not on sale — skipped", "Satışta yok — atlandı", "Sotuvda yo'q — o'tkazib yuborildi"), TextWrapping = TextWrapping.Wrap };
            warning.Bind(TextBlock.ForegroundProperty, warning.GetResourceObservable("BrushDangerOnSoft"));
            texts.Children.Add(warning);
        }
        else
        {
            warning = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
            warning.Bind(TextBlock.ForegroundProperty, warning.GetResourceObservable("BrushTextSoft"));
            texts.Children.Add(warning);
        }
        var error = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        error.Bind(TextBlock.ForegroundProperty, error.GetResourceObservable("BrushDangerOnSoft"));
        texts.Children.Add(error);
        grid.Children.Add(texts);

        var unit = weighed ? T("кг", "кг", "kg", "kg", "kg") : T("шт", "даана", "pcs", "adet", "dona");
        var stepper = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center, IsEnabled = available };
        var minus = StepButton("−", T("Меньше", "Азыраак", "Less", "Daha az", "Kamroq") + ": " + name);
        var plus = StepButton("+", T("Больше", "Көбүрөөк", "More", "Daha fazla", "Ko'proq") + ": " + name);
        var qty = SectionCards.Field(new TextBox
        {
            Text = MoneyText.Weight(MeatSets.NormalizeQuantity(MeatSets.ClampQuantity(line.Quantity), weighed)), Width = 88, MinHeight = 48, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = available,
        });
        AutomationProperties.SetName(qty, T("Количество", "Саны", "Quantity", "Miktar", "Miqdor") + ": " + name);
        var unitText = new ThemedText("NurFontBody") { Text = unit, VerticalAlignment = VerticalAlignment.Center, Width = 60 }; // 2026-12-20: фиксированная ширина — «даана» (ky) не сдвигает колонки
        unitText.Bind(TextBlock.ForegroundProperty, unitText.GetResourceObservable("BrushTextSoft"));
        stepper.Children.Add(minus);
        stepper.Children.Add(qty);
        stepper.Children.Add(plus);
        stepper.Children.Add(unitText);
        Grid.SetColumn(stepper, 1);
        grid.Children.Add(stepper);

        var total = new ThemedText("NurFontBody") { MinWidth = 110, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = "—" };
        total.Classes.Add("num");
        total.Bind(TextBlock.ForegroundProperty, total.GetResourceObservable("BrushText"));
        Grid.SetColumn(total, 2);
        grid.Children.Add(total);

        minus.Click += (_, _) => Nudge(index, weighed, -1);
        plus.Click += (_, _) => Nudge(index, weighed, +1);
        qty.TextChanged += (_, _) =>
        {
            if (_syncing)
                return;
            // 2026-12-20: пустое, нулевое, нечисловое и дробные штуки не принимаем молча — поле красное, «В корзину» выключена, чек не расходится с полем.
            if (MeatSets.TryParseQuantity(qty.Text, weighed, out var value, out var problem))
                _quantities[index] = value;
            SetRowError(index, problem is { Length: > 0 } ? problem : null);
            Refresh();
        };

        _rows.Add(new RowState { Qty = qty, Total = total, Minus = minus, Plus = plus, Warning = warning, Error = error, Weighed = weighed });
        return grid;
    }

    private static Button StepButton(string glyph, string accessibleName)
    {
        var b = new Button { Content = glyph, Width = 48, Height = 48, MinWidth = 48, MinHeight = 48, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        b.Classes.Add("modal-secondary");
        AutomationProperties.SetName(b, accessibleName);
        return b;
    }

    private void Nudge(int index, bool weighed, int direction)
    {
        var current = _quantities.TryGetValue(index, out var q) ? q : _set.Lines[index].Quantity;
        _quantities[index] = MeatSets.Nudge(current, weighed, direction);
        _syncing = true;
        _rows[index].Qty.Text = MoneyText.Weight(_quantities[index]);
        _syncing = false;
        SetRowError(index, null);
        Refresh();
    }

    /// <summary>Подсветить поле строки как ошибку (текст — под названием) или снять подсветку.</summary>
    private void SetRowError(int index, string? problem)
    {
        if (index < 0 || index >= _rows.Count)
            return;
        var row = _rows[index];
        row.Error.Text = problem ?? "";
        row.Error.IsVisible = problem is not null;
        if (problem is null)
        {
            _invalid.Remove(index);
            row.Qty.ClearValue(TemplatedControl.ForegroundProperty);
            row.Qty.ClearValue(TemplatedControl.BorderBrushProperty);
        }
        else
        {
            _invalid.Add(index);
            row.Qty.Bind(TemplatedControl.ForegroundProperty, row.Qty.GetResourceObservable("BrushDangerOnSoft"));
            row.Qty.Bind(TemplatedControl.BorderBrushProperty, row.Qty.GetResourceObservable("BrushDanger"));
        }
    }

    private void Refresh()
    {
        var plan = MeatSets.BuildPlan(_set, _find, _quantities);
        for (var i = 0; i < plan.Lines.Count && i < _rows.Count; i++)
        {
            var line = plan.Lines[i];
            var row = _rows[i];
            row.Total.Text = line.Available && !_invalid.Contains(i) ? MoneyText.Som(line.LineTotal) : "—";
            if (line.Available && row.Warning is not null)
            {
                row.Warning.IsVisible = line.ShortOfStock;
                if (line.ShortOfStock)
                    row.Warning.Text = T($"Остаток {MoneyText.Weight(line.Stock ?? 0m)} — меньше, чем нужно", $"Калдык {MoneyText.Weight(line.Stock ?? 0m)} — керектен аз",
                        $"Only {MoneyText.Weight(line.Stock ?? 0m)} left — less than needed", $"Kalan {MoneyText.Weight(line.Stock ?? 0m)} — gerekenden az", $"Qoldiq {MoneyText.Weight(line.Stock ?? 0m)} — kerakdan kam");
            }
        }
        var addable = plan.Addable.Count;
        var hasInvalid = _invalid.Count > 0;
        _add.IsEnabled = addable > 0 && !hasInvalid;
        _summaryNote.IsVisible = addable > 0 && !hasInvalid;
        _summary.Text = hasInvalid
            ? T("Исправьте количество в строках, отмеченных красным", "Кызыл белгиленген саптардагы санды оңдоңуз", "Fix the quantity in the rows marked red", "Kırmızı işaretli satırlardaki miktarı düzeltin", "Qizil belgilangan qatorlardagi miqdorni to'g'rilang")
            : addable == 0
            ? T("Нечего класть в корзину", "Корзинага салууга эч нерсе жок", "Nothing to add to the cart", "Sepete eklenecek bir şey yok", "Savatga qo'shadigan narsa yo'q")
            : T($"Итого {MoneyText.Som(plan.Total)}", $"Жыйынтыгы {MoneyText.Som(plan.Total)}", $"Total {MoneyText.Som(plan.Total)}", $"Toplam {MoneyText.Som(plan.Total)}", $"Jami {MoneyText.Som(plan.Total)}")
              + (plan.MissingCount > 0 ? " · " + T($"нет в продаже: {plan.MissingCount}", $"сатууда жок: {plan.MissingCount}", $"not on sale: {plan.MissingCount}", $"satışta yok: {plan.MissingCount}", $"sotuvda yo'q: {plan.MissingCount}") : "");
    }

    private void Commit()
    {
        if (_invalid.Count > 0)
            return; // в поле ошибка — в чек не кладём то, чего кассир не видит
        Result = MeatSets.BuildPlan(_set, _find, _quantities).Addable;
        Close(true);
    }

    /// <summary>Для проверок.</summary>
    public IReadOnlyList<MeatCartLine> PlanForTests() => MeatSets.BuildPlan(_set, _find, _quantities).Lines;

    public void NudgeForTests(int index, int direction) => Nudge(index, PlanForTests()[index].IsWeighed, direction);

    public void SetQuantityForTests(int index, string text) => _rows[index].Qty.Text = text;

    public void CommitForTests() => Commit();
}
