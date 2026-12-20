using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// 2026-12-20 (ТЗ «Мясной отдел», М1/М2): окно «Наборы» — правка наборов («для плова», «для супа», «для шашлыка») и кнопок суммы для окна «Взвесить». Слева список наборов, справа название и строки (товар и вес/штуки по умолчанию);
/// «Добавить товары» — тот же выбор с поиском, что у комплектов (<see cref="BundleItemPickerDialog"/>). Сохранение — файл компании (<see cref="MeatSets"/>), кнопки суммы — <see cref="MeatCounterSettings"/>.
/// Открывается из настроек кассы (раздел «Мясной отдел») и из окна владельца: для обоих — один публичный способ <see cref="OpenAsync"/>. Править может владелец/администратор (право «Склад: редактирование», как карточка товара).
/// Окно собрано в коде, цвета и шрифты — токены темы, кнопки и поля ≥ 48 px.
/// </summary>
public sealed class MeatSetsEditorDialog : Window
{
    private readonly List<MeatSet> _sets;
    private readonly IReadOnlyList<CatalogProductTileVm> _catalog;
    private readonly ListBox _listBox = new() { MinHeight = 160, ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((text, _) => new ThemedText("NurFontBody") { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, true) }; // 2026-12-20: длинное имя набора переносится, а не вылезает за список
    private readonly StackPanel _right = new() { Spacing = 8 };
    private readonly TextBox _presets;
    private readonly TextBlock _error = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private Border _errorBox = null!;
    private bool _suspend;
    private readonly string _initialSets;    // 2026-12-20: снимок «как открыли» — по нему видно, есть ли несохранённые правки
    private readonly string _initialPresets;

    /// <summary>Записаны ли наборы (кнопка «Сохранить»).</summary>
    public bool Saved { get; private set; }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Публичный способ открыть редактор (касса: «Настройки», окно владельца: вкладка «Наборы» / пункт меню). Возвращает true, если наборы записаны.
    /// Без права править товары окно не открывается — вместо него понятное сообщение.</summary>
    public static async Task<bool> OpenAsync(Window? owner)
    {
        try
        {
            if (!CanEdit())
            {
                PosMessageBox.Show(PosDialogHost.ResolveOwner(owner), T("Править наборы может владелец или администратор.", "Топтомдорду ээси же администратор оңдой алат.",
                        "Only the owner or an administrator can edit sets.", "Setleri yalnızca sahip veya yönetici düzenleyebilir.", "To'plamlarni faqat egasi yoki administrator tahrirlay oladi."),
                    T("Мясной отдел", "Эт бөлүмү", "Meat counter", "Et reyonu", "Go'sht bo'limi"), MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            var dialog = new MeatSetsEditorDialog(MeatSets.Load());
            await PosDialogHost.ShowModalAsync(dialog, owner).ConfigureAwait(true);
            return dialog.Saved;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Мясной отдел: окно наборов не открылось: {ex}", "WARNING");
            return false;
        }
    }

    /// <summary>Править наборы может тот, кто может править товары (владелец/администратор; автономный режим — владелец).</summary>
    public static bool CanEdit()
    {
        try
        {
            return App.GetRequiredService<NurMarketKassa.Core.Contracts.IPermissionService>().HasPermission(NurMarketKassa.Core.Contracts.PosPermissions.EditProducts);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public MeatSetsEditorDialog(IEnumerable<MeatSet> sets, IReadOnlyList<CatalogProductTileVm>? catalog = null)
    {
        _sets = sets.Select(Clone).ToList();
        _catalog = catalog ?? CatalogCacheService.Products;
        Title = T("Наборы — правка", "Топтомдор — оңдоо", "Sets — edit", "Setler — düzenle", "To'plamlar — tahrirlash");
        SectionCards.AsModal(this, 900);

        var left = new StackPanel { Spacing = 8, Width = 240 };
        _listBox.SelectionChanged += (_, _) => { if (!_suspend) BuildRight(); };
        AutomationProperties.SetName(_listBox, T("Наборы", "Топтомдор", "Sets", "Setler", "To'plamlar"));
        left.Children.Add(_listBox);
        var newSet = SectionCards.Secondary(T("Новый набор", "Жаңы топтом", "New set", "Yeni set", "Yangi to'plam"));
        newSet.Click += (_, _) => AddSet();
        var delete = SectionCards.Secondary(T("Удалить набор", "Топтомду өчүрүү", "Delete set", "Seti sil", "To'plamni o'chirish"));
        delete.Click += async (_, _) => await DeleteSetAsync().ConfigureAwait(true);
        left.Children.Add(newSet);
        left.Children.Add(delete);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,16,*") };
        body.Children.Add(left);
        Grid.SetColumn(_right, 2);
        body.Children.Add(_right);

        // 2026-12-20 (М2): кнопки суммы окна «Взвесить» — до 6 значений через пробел.
        _presets = SectionCards.Field(new TextBox
        {
            Text = string.Join(" ", MeatCounterSettings.AmountPresets.Select(p => MoneyText.Weight(p, "0.##"))),
            VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 48, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left,
            Watermark = "100 300 500 1000 2000",
        });
        AutomationProperties.SetName(_presets, T("Кнопки суммы при взвешивании", "Таразага тартууда сумма баскычтары", "Amount buttons when weighing", "Tartarken tutar düğmeleri", "Tortishda summa tugmalari"));
        var presetCaption = new ThemedText("NurFontCaption")
        {
            Text = T("Кнопки суммы при взвешивании, сом (до 6 значений через пробел)", "Таразага тартууда сумма баскычтары, сом (6га чейин, боштук менен)",
                "Amount buttons when weighing, som (up to 6 values, space-separated)", "Tartarken tutar düğmeleri, som (en fazla 6 değer, boşlukla)", "Tortishdagi summa tugmalari, so'm (6 tagacha, bo'sh joy bilan)"),
            TextWrapping = TextWrapping.Wrap,
        };
        presetCaption.Bind(TextBlock.ForegroundProperty, presetCaption.GetResourceObservable("BrushTextSoft"));
        var presetBox = new StackPanel { Spacing = 4, Margin = new Thickness(0, 12, 0, 0), Children = { presetCaption, _presets } };

        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += async (_, _) => await RequestCloseAsync().ConfigureAwait(true); // 2026-12-20: Esc и ✕ тоже идут через эту кнопку — правки без вопроса не теряем
        var save = SectionCards.Primary(T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"));
        save.Click += (_, _) => Save();
        _errorBox = SectionCards.ErrorBox(this, _error);
        _error.IsVisible = false;

        var content = new StackPanel { Spacing = 0, Children = { body, presetBox } };
        Content = SectionCards.Shell(Title!, T("Набор: название и товары с весом по умолчанию. Кассир кладёт набор в корзину одной кнопкой — отдельными строками.",
            "Топтом: аты жана демейки салмагы бар товарлар. Кассир топтомду бир баскыч менен себетке өзүнчө саптар менен салат.",
            "A set: a name and products with a default weight. The cashier adds the set to the cart with one button, as separate lines.",
            "Set: ad ve varsayılan ağırlıklı ürünler. Kasiyer seti tek tuşla ayrı satırlar olarak sepete ekler.",
            "To'plam: nom va standart og'irlikdagi mahsulotlar. Kassir to'plamni bir tugma bilan alohida qatorlar sifatida savatga qo'shadi."),
            new ScrollViewer { Content = content, MaxHeight = 540, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            SectionCards.Buttons(close, save), _errorBox);
        RefreshListBox(0);
        _initialSets = MeatSets.Serialize(_sets);
        _initialPresets = (_presets.Text ?? "").Trim();
    }

    private static MeatSet Clone(MeatSet s) => new()
    {
        Id = s.Id, Name = s.Name,
        Lines = s.Lines.Select(l => new MeatSetLine { ProductId = l.ProductId, Name = l.Name, Quantity = l.Quantity }).ToList(),
    };

    private MeatSet? Current => _listBox.SelectedIndex is >= 0 and var i && i < _sets.Count ? _sets[i] : null;

    private string ListText(MeatSet s) => $"{(string.IsNullOrWhiteSpace(s.Name) ? "…" : s.Name)} · {s.Lines.Count}";

    private void RefreshListBox(int select)
    {
        _suspend = true;
        _listBox.ItemsSource = _sets.Select(ListText).ToList();
        _listBox.SelectedIndex = _sets.Count == 0 ? -1 : Math.Clamp(select, 0, _sets.Count - 1);
        _suspend = false;
        BuildRight();
    }

    private void AddSet()
    {
        _sets.Add(new MeatSet { Name = T("Новый набор", "Жаңы топтом", "New set", "Yeni set", "Yangi to'plam") });
        RefreshListBox(_sets.Count - 1);
    }

    private async Task DeleteSetAsync()
    {
        if (Current is not { } cur)
            return;
        // 2026-12-20: удаление набора — с подтверждением (правки и так попадают в файл только после «Сохранить», но случайное нажатие стоило бы всего набора).
        var name = string.IsNullOrWhiteSpace(cur.Name) ? "…" : cur.Name;
        var ok = await PosDialogs.ConfirmYesNoModalAsync(this,
            T($"Удалить набор «{name}»? Он исчезнет после «Сохранить».", $"«{name}» топтомун өчүрөсүзбү? «Сактоо» басылгандан кийин жок болот.",
                $"Delete the set “{name}”? It disappears after “Save”.", $"«{name}» seti silinsin mi? «Kaydet»ten sonra kaybolur.", $"«{name}» to'plami o'chirilsinmi? «Saqlash» dan keyin yo'qoladi."),
            T("Удалить набор", "Топтомду өчүрүү", "Delete set", "Seti sil", "To'plamni o'chirish"),
            confirmText: T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"),
            cancelText: T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), danger: true).ConfigureAwait(true);
        if (!ok || !_sets.Contains(cur))
            return;
        var at = _sets.IndexOf(cur);
        _sets.Remove(cur);
        RefreshListBox(Math.Min(at, _sets.Count - 1));
    }

    /// <summary>Есть правки, которых нет в файле (наборы или кнопки суммы).</summary>
    private bool IsDirty() => MeatSets.Serialize(_sets) != _initialSets || (_presets.Text ?? "").Trim() != _initialPresets;

    /// <summary>«Закрыть»: без правок — просто закрыть; с правками — «Сохранить изменения?» (Сохранить / Не сохранять / Отмена).</summary>
    private async Task RequestCloseAsync()
    {
        try
        {
            if (Saved || !IsDirty())
            {
                Close(Saved);
                return;
            }
            var dialog = new SaveChangesDialog();
            await PosDialogHost.ShowModalAsync(dialog, this).ConfigureAwait(true);
            switch (dialog.Choice)
            {
                case SaveChangesDialog.Answer.Save:
                    Save(); // не прошла проверка — окно остаётся, причина в красной плашке
                    break;
                case SaveChangesDialog.Answer.Discard:
                    Close(Saved);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Мясной отдел: закрытие редактора наборов: {ex.Message}", "WARNING");
            Close(Saved);
        }
    }

    private void BuildRight()
    {
        _right.Children.Clear();
        if (Current is not { } set)
        {
            _right.Children.Add(SectionCards.Empty(this, T("Нажмите «Новый набор» — например «Для плова».", "«Жаңы топтом» баскычын басыңыз — мисалы «Палоо үчүн».",
                "Press “New set” — for example “For pilaf”.", "«Yeni set»e basın — örneğin «Pilav için».", "«Yangi to'plam» tugmasini bosing — masalan «Palov uchun».")));
            return;
        }
        var name = SectionCards.Field(new TextBox { Text = set.Name, MaxLength = MeatSets.MaxNameLength, VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 48,
            Watermark = T("Название, например «Для плова»", "Аталышы, мисалы «Палоо үчүн»", "Name, e.g. “For pilaf”", "Ad, örn. «Pilav için»", "Nomi, masalan «Palov uchun»") });
        AutomationProperties.SetName(name, T("Название набора", "Топтомдун аталышы", "Set name", "Set adı", "To'plam nomi"));
        name.TextChanged += (_, _) =>
        {
            set.Name = name.Text ?? "";
            var at = _listBox.SelectedIndex;
            _suspend = true;
            _listBox.ItemsSource = _sets.Select(ListText).ToList();
            _listBox.SelectedIndex = at;
            _suspend = false;
        };
        _right.Children.Add(name);

        var rows = new StackPanel { Spacing = 4 };
        foreach (var line in set.Lines.ToList())
            rows.Children.Add(BuildLineRow(set, line));
        if (set.Lines.Count == 0)
            rows.Children.Add(SectionCards.Empty(this, T("Товаров пока нет. Нажмите «Добавить товары».", "Товарлар азырынча жок. «Товар кошуу» баскычын басыңыз.", "No products yet. Press “Add products”.", "Henüz ürün yok. «Ürün ekle»ye basın.", "Mahsulot hozircha yo'q. «Mahsulot qo'shish» tugmasini bosing.")));
        _right.Children.Add(rows);

        var add = SectionCards.Secondary(T("Добавить товары", "Товар кошуу", "Add products", "Ürün ekle", "Mahsulot qo'shish"));
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += async (_, _) => await PickProductsAsync(set).ConfigureAwait(true);
        _right.Children.Add(add);
    }

    private Control BuildLineRow(MeatSet set, MeatSetLine line)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), MinHeight = 48 };
        var title = new ThemedText("NurFontBody") { Text = ReadableNames.ProductById(line.ProductId, line.Name), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("BrushText"));
        grid.Children.Add(title);
        var qty = SectionCards.Field(new TextBox
        {
            Text = MoneyText.Weight(line.Quantity), Width = 96, MinHeight = 48, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center,
        });
        AutomationProperties.SetName(qty, T("Вес или количество по умолчанию", "Демейки салмак же саны", "Default weight or quantity", "Varsayılan ağırlık veya miktar", "Standart og'irlik yoki miqdor") + ": " + title.Text);
        qty.TextChanged += (_, _) =>
        {
            if (decimal.TryParse((qty.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var q) && q > 0m)
                line.Quantity = MeatSets.ClampQuantity(q);
        };
        Grid.SetColumn(qty, 1);
        grid.Children.Add(qty);
        var remove = new Button { Content = "✕", MinWidth = 48, MinHeight = 48, VerticalAlignment = VerticalAlignment.Center };
        remove.Classes.Add("modal-ghost");
        AutomationProperties.SetName(remove, T("Убрать из набора", "Топтомдон алып салуу", "Remove from set", "Setten kaldır", "To'plamdan olib tashlash") + ": " + title.Text);
        remove.Click += (_, _) => { set.Lines.Remove(line); RefreshListBox(_listBox.SelectedIndex); };
        Grid.SetColumn(remove, 2);
        grid.Children.Add(remove);
        return grid;
    }

    private async Task PickProductsAsync(MeatSet set)
    {
        var picker = new BundleItemPickerDialog(_catalog, set.Lines.Select(l => l.ProductId));
        if (await PosDialogHost.ShowModalAsync(picker, this).ConfigureAwait(true) != true)
            return;
        var keep = picker.Result.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        set.Lines.RemoveAll(l => !keep.Contains(l.ProductId));
        foreach (var product in picker.Result)
            if (!set.Lines.Any(l => string.Equals(l.ProductId, product.Id, StringComparison.OrdinalIgnoreCase)))
                set.Lines.Add(new MeatSetLine { ProductId = product.Id, Name = product.Title, Quantity = 1m });
        RefreshListBox(_listBox.SelectedIndex);
    }

    private void Save()
    {
        // 2026-12-20: кнопки суммы — тем же строгим разбором, что во вкладке настроек владельца (MeatPresetsText): ошибка с причиной, а не молчаливая подгонка.
        // Разбираем ДО записи наборов, чтобы при ошибке не записалась половина.
        string? problem = null;
        IReadOnlyList<decimal> sums = Array.Empty<decimal>();
        if (!MeatPresetsText.TryParse(_presets.Text, out sums, out var sumError, allowFraction: false, max: MeatCounterSettings.MaxAmountPreset))
            problem = T("Кнопки суммы: ", "Сумма баскычтары: ", "Sum buttons: ", "Tutar düğmeleri: ", "Summa tugmalari: ") + sumError;
        problem ??= MeatSets.Save(_sets);
        if (problem is null)
        {
            var parsed = sums.ToList();
            problem = MeatCounterSettings.Update(d => d.AmountPresets = parsed);
        }
        _error.Text = problem ?? "";
        _error.IsVisible = problem is not null;
        if (problem is null)
        {
            Saved = true;
            Close(true);
        }
    }

    /// <summary>2026-12-20: «Сохранить изменения?» — три ответа. Собрано в коде, кнопки ≥ 48 px; Esc и ✕ = «Отмена» (остаться в редакторе).</summary>
    private sealed class SaveChangesDialog : Window
    {
        public enum Answer { Cancel, Save, Discard }

        public Answer Choice { get; private set; } = Answer.Cancel;

        public SaveChangesDialog()
        {
            Title = T("Сохранить изменения?", "Өзгөртүүлөр сакталсынбы?", "Save changes?", "Değişiklikler kaydedilsin mi?", "O'zgarishlar saqlansinmi?");
            SectionCards.AsModal(this, 520);
            var cancel = SectionCards.Cancel(T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
            cancel.Click += (_, _) => Close(false);
            var discard = SectionCards.Secondary(T("Не сохранять", "Сактабоо", "Don't save", "Kaydetme", "Saqlamaslik"));
            discard.Click += (_, _) => { Choice = Answer.Discard; Close(true); };
            var save = SectionCards.Primary(T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"), isDefault: true);
            save.Click += (_, _) => { Choice = Answer.Save; Close(true); };
            var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var b in new[] { cancel, discard, save })
            {
                b.Margin = new Thickness(12, 0, 0, 8);
                buttons.Children.Add(b);
            }
            var text = new ThemedText("NurFontBody") { Text = T("В наборах и кнопках суммы есть несохранённые правки.", "Топтомдордо жана сумма баскычтарында сакталбаган өзгөртүүлөр бар.",
                "There are unsaved changes in the sets and amount buttons.", "Setlerde ve tutar düğmelerinde kaydedilmemiş değişiklikler var.", "To'plamlar va summa tugmalarida saqlanmagan o'zgarishlar bor."), TextWrapping = TextWrapping.Wrap };
            text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("BrushText"));
            Content = SectionCards.Shell(Title!, null, text, buttons);
        }
    }

    /// <summary>Для проверок.</summary>
    public IReadOnlyList<MeatSet> SetsForTests => _sets;

    public void SaveForTests() => Save();
}
