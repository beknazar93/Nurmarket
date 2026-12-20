using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 («Простая касса», просьба клиентов): какие кнопки в главном ряду и в каком порядке, их клавиши, подписи клавиш
/// и «Моя панель» с товарами и действиями (как кнопки на весах). Меняется черновик; на диск и на кассу — только по «Сохранить».</summary>
public sealed class SimpleKassaSetupWindow : Window
{
    private readonly PosHotkeyService _hotkeys = new();
    private readonly SimpleKassaSettings _draft;
    private readonly List<string> _buttons;
    private readonly List<SimpleKassaPanelItem> _panel;
    private readonly StackPanel _buttonRows = new() { Spacing = 6 };
    private readonly WrapPanel _buttonAdd = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _panelRows = new() { Spacing = 6 };
    private readonly StackPanel _found = new() { Spacing = 4 };
    private readonly ComboBox _panelAction = new() { MinHeight = 44, MinWidth = 260 };
    private readonly TextBox _panelSearch = new();
    private readonly CheckBox _showKeys = new() { MinHeight = 44 };
    private readonly TextBlock _error = new() { FontSize = 13.5, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private string? _capturing;
    private readonly Func<string, bool> _takenByGroup; // на клавише F1–F12 группа быстрых товаров

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static bool _open;

    /// <summary>Открыть окно настройки поверх <paramref name="owner"/>; второе нажатие, пока окно открыто, ничего не делает.</summary>
    public static async Task OpenAsync(Window owner)
    {
        if (_open)
            return;
        _open = true;
        try
        {
            var catalog = (owner.DataContext as MainWindowViewModel)?.Catalog;
            var window = new SimpleKassaSetupWindow(owner.ClientSize.Height, key => catalog?.HasProductsInHotkeyGroup(key) == true);
            await PosDialogHost.ShowModalAsync(window, owner).ConfigureAwait(true);
        }
        finally
        {
            _open = false;
        }
    }

    public SimpleKassaSetupWindow(double ownerHeight, Func<string, bool>? takenByGroup = null)
    {
        _takenByGroup = takenByGroup ?? (_ => false);
        _draft = UserPreferences.Instance.SimpleKassa?.Clone() ?? new SimpleKassaSettings();
        _buttons = SimpleKassaRules.NormalizeButtons(_draft.Buttons);
        _panel = SimpleKassaRules.NormalizePanel(_draft.Panel);

        Title = SimpleKassaActions.SetupTitle;
        SectionCards.AsModal(this, 720);

        var root = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 14, 0) };
        _showKeys.Content = T("Показывать клавиши на кнопках", "Баскычтарда клавишаларды көрсөтүү", "Show keys on the buttons", "Düğmelerde tuşları göster",
            "Tugmalarda klavishalarni ko'rsatish");
        _showKeys.IsChecked = _draft.ShowKeys;
        root.Children.Add(_showKeys);

        root.Children.Add(Heading(T("Главные кнопки (по порядку)", "Башкы баскычтар (тартиби менен)", "Main buttons (in order)", "Ana düğmeler (sırayla)",
            "Asosiy tugmalar (tartib bilan)")));
        root.Children.Add(Note(T("Кнопка клавиши: нажмите её, затем клавишу (F1–F12, Ctrl+…). Delete — снять клавишу. «Оплата» и «Доп. функции» убрать нельзя.",
            "Клавиша баскычы: аны басып, андан кийин клавишаны басыңыз (F1–F12, Ctrl+…). Delete — клавишаны алып салуу. «Төлөө» жана «Кошумча функциялар» алынбайт.",
            "Key button: press it, then press a key (F1–F12, Ctrl+…). Delete removes the key. “Pay” and “More” cannot be removed.",
            "Tuş düğmesi: basın, sonra tuşa basın (F1–F12, Ctrl+…). Delete tuşu kaldırır. «Ödeme» ve «Ek işlevler» kaldırılamaz.",
            "Klavisha tugmasi: uni bosing, keyin klavishani bosing (F1–F12, Ctrl+…). Delete — klavishani olib tashlash. «To'lov» va «Qo'shimcha» o'chirilmaydi.")));
        root.Children.Add(_buttonRows);
        root.Children.Add(_buttonAdd);

        root.Children.Add(Heading(SimpleKassaActions.PanelTitle));
        root.Children.Add(Note(T("Свои кнопки товаров и действий справа от чека, как кнопки на весах.", "Чектин оң жагындагы товар жана аракет баскычтары, таразадагыдай.",
            "Your own product and action buttons to the right of the receipt, like scale keys.", "Fişin sağında kendi ürün ve işlem düğmeleriniz, terazi tuşları gibi.",
            "Chekning o'ng tomonida o'z mahsulot va amal tugmalaringiz, tarozi tugmalaridek.")));
        root.Children.Add(_panelRows);

        _panelAction.ItemsSource = SimpleKassaRules.AllActions.Select(id => new ComboBoxItem { Content = SimpleKassaActions.Title(id), Tag = id }).ToList();
        _panelAction.SelectedIndex = 0;
        AutomationProperties.SetName(_panelAction, T("Действие для панели", "Панель үчүн аракет", "Action for the panel", "Panel için işlem", "Panel uchun amal"));
        var addAction = Small(T("Добавить действие", "Аракет кошуу", "Add action", "İşlem ekle", "Amal qo'shish"), () =>
        {
            if (_panelAction.SelectedItem is ComboBoxItem { Tag: string id })
                AddPanel(new SimpleKassaPanelItem { Kind = SimpleKassaPanelItem.ActionKind, Id = id, Title = SimpleKassaActions.Title(id) });
        });
        root.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, Children = { _panelAction, addAction } });

        _panelSearch.Watermark = T("Добавить товар: название, штрихкод, код", "Товар кошуу: аты, штрихкод, код", "Add a product: name, barcode, code",
            "Ürün ekle: ad, barkod, kod", "Mahsulot qo'shish: nomi, shtrix-kod, kod");
        AutomationProperties.SetName(_panelSearch, _panelSearch.Watermark);
        SectionCards.Field(_panelSearch);
        _panelSearch.TextChanged += (_, _) => FillFound();
        root.Children.Add(_panelSearch);
        root.Children.Add(_found);

        var scroll = new ScrollViewer
        {
            Content = root, MaxHeight = Math.Clamp(ownerHeight - 270, 300, 620),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        var reset = SectionCards.Ghost(T("По умолчанию", "Демейки", "Defaults", "Varsayılan", "Standart holat"));
        reset.Click += (_, _) => Reset();
        var cancel = SectionCards.Cancel(T("Отмена", "Жок", "Cancel", "İptal", "Bekor qilish"));
        cancel.Click += (_, _) => Close(false);
        var save = SectionCards.Primary(T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"));
        save.Click += (_, _) => Save();

        var errorBox = SectionCards.ErrorBox(this, _error);
        var footer = new StackPanel { Spacing = 8, Children = { errorBox, SectionCards.Buttons(reset, cancel, save) } };
        Content = SectionCards.Shell(SimpleKassaActions.SetupTitle, SimpleKassaActions.ModeTitle, scroll, footer);

        AddHandler(KeyDownEvent, OnCaptureKey, RoutingStrategies.Tunnel);
        Refresh();
    }

    private TextBlock Heading(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 6, 0, 0) };

    private TextBlock Note(string text)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BrushTextSoft"));
        return t;
    }

    private static Button Small(string text, Action action, string? name = null)
    {
        var b = new Button
        {
            Content = text, MinHeight = 44, MinWidth = 44, Margin = new Thickness(6, 0, 0, 6), Padding = new Thickness(12, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        b.Classes.Add("modal-secondary");
        AutomationProperties.SetName(b, name ?? text);
        ToolTip.SetTip(b, name ?? text);
        b.Click += (_, _) => action();
        return b;
    }

    private void Refresh()
    {
        _buttonRows.Children.Clear();
        for (var i = 0; i < _buttons.Count; i++)
        {
            var id = _buttons[i];
            var index = i;
            var title = SimpleKassaActions.Title(id);
            var key = SimpleKassaRules.KeyFor(_draft, id);
            var keyText = _capturing == id
                ? T("Нажмите клавишу…", "Клавишаны басыңыз…", "Press a key…", "Bir tuşa basın…", "Klavishani bosing…")
                : key.Length > 0 ? PosHotkeyService.Display(key) : T("Клавиша —", "Клавиша —", "Key —", "Tuş —", "Klavisha —");
            var keyButton = Small(keyText, () =>
            {
                _capturing = id;
                ShowError(null);
                Refresh();
            }, T("Клавиша: ", "Клавиша: ", "Key: ", "Tuş: ", "Klavisha: ") + title);
            keyButton.Width = 190;
            var up = Small("▲", () => Move(_buttons, index, -1), T("Выше: ", "Жогору: ", "Move up: ", "Yukarı: ", "Yuqoriga: ") + title);
            up.IsEnabled = index > 0;
            var down = Small("▼", () => Move(_buttons, index, 1), T("Ниже: ", "Төмөн: ", "Move down: ", "Aşağı: ", "Pastga: ") + title);
            down.IsEnabled = index < _buttons.Count - 1;
            var remove = Small("✕", () =>
            {
                _buttons.RemoveAt(index);
                Refresh();
            }, T("Убрать: ", "Алып салуу: ", "Remove: ", "Kaldır: ", "Olib tashlash: ") + title);
            remove.IsEnabled = id is not (SimpleKassaRules.Pay or SimpleKassaRules.More);
            _buttonRows.Children.Add(Row(title, keyButton, up, down, remove));
            // 2026-12-04 (живая проверка): группа быстрых товаров на той же клавише важнее — без предупреждения кнопка «не работала» по клавише
            if (PosHotkeyService.IsBareFunctionKey(key) && _takenByGroup(key))
                _buttonRows.Children.Add(GroupKeyWarning(title, PosHotkeyService.Display(key)));
        }

        _buttonAdd.Children.Clear();
        if (_buttons.Count < SimpleKassaRules.MaxButtons)
            foreach (var id in SimpleKassaRules.AllActions.Where(a => !_buttons.Contains(a)))
            {
                var add = id;
                var chip = Small("+ " + SimpleKassaActions.Title(add), () =>
                {
                    // новая кнопка встаёт перед «Оплатой», чтобы та осталась в правом нижнем углу
                    var pay = _buttons.IndexOf(SimpleKassaRules.Pay);
                    _buttons.Insert(pay >= 0 ? pay : _buttons.Count, add);
                    Refresh();
                });
                chip.Margin = new Thickness(0, 0, 6, 6);
                _buttonAdd.Children.Add(chip);
            }

        _panelRows.Children.Clear();
        for (var i = 0; i < _panel.Count; i++)
        {
            var item = _panel[i];
            var index = i;
            var title = item.Kind == SimpleKassaPanelItem.ActionKind ? SimpleKassaActions.Title(item.Id) : item.Title;
            var up = Small("▲", () => Move(_panel, index, -1), T("Выше: ", "Жогору: ", "Move up: ", "Yukarı: ", "Yuqoriga: ") + title);
            up.IsEnabled = index > 0;
            var down = Small("▼", () => Move(_panel, index, 1), T("Ниже: ", "Төмөн: ", "Move down: ", "Aşağı: ", "Pastga: ") + title);
            down.IsEnabled = index < _panel.Count - 1;
            var remove = Small("✕", () =>
            {
                _panel.RemoveAt(index);
                Refresh();
            }, T("Убрать: ", "Алып салуу: ", "Remove: ", "Kaldır: ", "Olib tashlash: ") + title);
            _panelRows.Children.Add(Row(title, up, down, remove));
        }
        if (_panel.Count == 0)
            _panelRows.Children.Add(Note(T("Панель пустая — на кассе её не видно.", "Панель бош — кассада көрүнбөйт.", "The panel is empty — it is hidden on the register.",
                "Panel boş — kasada görünmez.", "Panel bo'sh — kassada ko'rinmaydi.")));
    }

    private TextBlock GroupKeyWarning(string title, string key)
    {
        var note = Note(T($"{key} занята группой быстрых товаров: по этой клавише откроется группа, а не «{title}». Выберите другую клавишу.",
            $"{key} клавишасын тез товарлардын тобу ээлеген: бул клавиша «{title}» эмес, топту ачат. Башка клавиша тандаңыз.",
            $"{key} is taken by a quick-products group: this key opens the group, not “{title}”. Choose another key.",
            $"{key} bir hızlı ürün grubunda: bu tuş «{title}» yerine grubu açar. Başka bir tuş seçin.",
            $"{key} tezkor mahsulotlar guruhiga band: bu klavisha «{title}» o'rniga guruhni ochadi. Boshqa klavisha tanlang."));
        note.Name = "GroupKeyWarning";
        note.FontWeight = FontWeight.SemiBold;
        note.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BrushWarning"));
        return note;
    }

    private static Grid Row(string title, params Control[] controls)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*" + string.Concat(Enumerable.Repeat(",Auto", controls.Length))) };
        grid.Children.Add(new ThemedText("NurFontBody")
        {
            Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        });
        for (var i = 0; i < controls.Length; i++)
        {
            controls[i].Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(controls[i], i + 1);
            grid.Children.Add(controls[i]);
        }
        return grid;
    }

    private void Move<TItem>(List<TItem> list, int index, int delta)
    {
        var next = index + delta;
        if (index < 0 || index >= list.Count || next < 0 || next >= list.Count)
            return;
        (list[index], list[next]) = (list[next], list[index]);
        Refresh();
    }

    private void AddPanel(SimpleKassaPanelItem item)
    {
        if (_panel.Count >= SimpleKassaRules.MaxPanelItems)
        {
            ShowError(T($"На панели не больше {SimpleKassaRules.MaxPanelItems} кнопок.", $"Панелде {SimpleKassaRules.MaxPanelItems} баскычтан ашпайт.",
                $"The panel holds up to {SimpleKassaRules.MaxPanelItems} buttons.", $"Panelde en fazla {SimpleKassaRules.MaxPanelItems} düğme olabilir.",
                $"Panelda {SimpleKassaRules.MaxPanelItems} tadan ortiq tugma bo'lmaydi."));
            return;
        }
        if (_panel.Any(x => x.Kind == item.Kind && x.Id == item.Id))
            return;
        ShowError(null);
        _panel.Add(item);
        Refresh();
    }

    private void FillFound()
    {
        _found.Children.Clear();
        var query = _panelSearch.Text;
        if (string.IsNullOrWhiteSpace(query))
            return;
        var found = NurMarketKassa.Core.Application.SearchMatch.Products(LocalProductRepository.Instance.LoadAllTiles(), query).Take(6).ToList();
        if (found.Count == 0)
            _found.Children.Add(Note(T("Ничего не найдено.", "Эч нерсе табылган жок.", "Nothing found.", "Hiçbir şey bulunamadı.", "Hech narsa topilmadi.")));
        foreach (var product in found)
        {
            var tile = product;
            var add = Small("+ " + tile.Title + " · " + tile.PriceLine,
                () => AddPanel(new SimpleKassaPanelItem { Kind = SimpleKassaPanelItem.ProductKind, Id = tile.Id, Title = tile.Title }));
            add.Margin = new Thickness(0);
            add.HorizontalAlignment = HorizontalAlignment.Stretch;
            add.HorizontalContentAlignment = HorizontalAlignment.Left;
            _found.Children.Add(add);
        }
    }

    private void OnCaptureKey(object? sender, KeyEventArgs e)
    {
        if (_capturing is not { } id)
            return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _capturing = null;
            Refresh();
            return;
        }
        if (!_hotkeys.TryCaptureButtonKey(e, out var gesture, out var error))
            return;
        e.Handled = true;
        if (error is null && !string.IsNullOrEmpty(gesture)
            && _buttons.FirstOrDefault(other => other != id && string.Equals(SimpleKassaRules.KeyFor(_draft, other), gesture, StringComparison.OrdinalIgnoreCase)) is { } taken)
            error = T($"{PosHotkeyService.Display(gesture)} уже у кнопки «{SimpleKassaActions.Title(taken)}».",
                $"{PosHotkeyService.Display(gesture)} «{SimpleKassaActions.Title(taken)}» баскычында.",
                $"{PosHotkeyService.Display(gesture)} is already on “{SimpleKassaActions.Title(taken)}”.",
                $"{PosHotkeyService.Display(gesture)} zaten «{SimpleKassaActions.Title(taken)}» düğmesinde.",
                $"{PosHotkeyService.Display(gesture)} «{SimpleKassaActions.Title(taken)}» tugmasida.");
        ShowError(error);
        if (error is null)
        {
            (_draft.Keys ??= new Dictionary<string, string>())[id] = gesture ?? "";
            _capturing = null;
        }
        Refresh();
    }

    private void ShowError(string? text) => SectionCards.ShowError(_error, text);

    private void Reset()
    {
        _capturing = null;
        _draft.Keys = null;
        _showKeys.IsChecked = false;
        _buttons.Clear();
        _buttons.AddRange(SimpleKassaRules.DefaultButtons);
        ShowError(null);
        Refresh();
    }

    private void Save()
    {
        // включён ли режим, окно настройки не меняет — берём то, что сейчас в настройках
        _draft.Enabled = UserPreferences.Instance.SimpleKassa?.Enabled == true;
        _draft.ShowKeys = _showKeys.IsChecked == true;
        var buttons = SimpleKassaRules.NormalizeButtons(_buttons);
        _draft.Buttons = buttons.SequenceEqual(SimpleKassaRules.DefaultButtons) ? null : buttons;
        _draft.Panel = _panel.Count == 0 ? null : _panel.ToList();
        UserPreferences.Instance.SimpleKassa = _draft;
        UserPreferences.Instance.SaveToDisk();
        App.GetRequiredService<MainWindowHostBridge>().Window?.RefreshLayoutMode();
        Close(true);
    }
}
