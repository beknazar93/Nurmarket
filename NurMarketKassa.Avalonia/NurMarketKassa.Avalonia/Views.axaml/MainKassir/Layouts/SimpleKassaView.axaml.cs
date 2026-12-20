using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

/// <summary>2026-12-04 (отзывы клиентов): «Простая касса» — только вид. Каталог, чек, оплата, права и сканер — те же, что у обычной кассы:
/// кнопки вызывают готовые команды корзины и меню. Вместо всплывающих окон «Быстрые товары», «Изменить товар» и «Доп. функции»
/// открываются страницей на месте чека (крупные кнопки, Esc — закрыть).</summary>
public partial class SimpleKassaView : KassaLayoutBase
{
    public const string QuickPage = "quick";
    public const string EditPage = "edit";
    public const string MorePage = "more";

    private readonly PosHotkeyService _hotkeys = new();
    private readonly Dictionary<string, Button> _keys = new();
    private MainWindowViewModel? _hooked;
    private string? _page;
    private string? _selectedItemId;
    private IReadOnlyList<CatalogProductTileVm>? _searchTiles;
    private (bool, bool, bool) _builtRights;
    private bool _rightsCheckQueued;

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public SimpleKassaView()
    {
        InitializeComponent();
        SearchBox = LayoutBarcodeInput;
        // 2026-12-13 (владелец: кнопка камеры везде, где есть сканер): в поле кода — код с камеры уходит в чек как скан сканера (как в обычной кассе)
        var camera = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(null, size: 44) { Name = "CodeCameraButton", Margin = new Thickness(6, 0, 0, 0) };
        Grid.SetColumn(camera, 3);
        TopGrid.Children.Add(camera);
        LinesList.SelectionChanged += (_, _) =>
        {
            // чек пересобрали — выделение пропадает само; помним последнюю выбранную строку и возвращаем её (SyncSelection)
            if (SelectedLine is { } line)
                _selectedItemId = line.ItemId;
        };
        DataContextChanged += (_, _) => Hook();
        AttachedToVisualTree += (_, _) =>
        {
            Hook();
            Rebuild();
        };
        DetachedFromVisualTree += (_, _) => Unhook();
        SizeChanged += (_, _) => ApplyKeyHeights();
    }

    private static SimpleKassaSettings Settings => UserPreferences.Instance.SimpleKassa ?? new SimpleKassaSettings();

    private MainWindow? Window => TopLevel.GetTopLevel(this) as MainWindow;

    /// <summary>Строка чека, с которой работают «Количество», «+», «−», «Изменить» и «Удалить» (и клавиши «−», Delete).</summary>
    public CartLineItemVm? SelectedLine => LinesList.SelectedItem as CartLineItemVm;

    /// <summary>Открытая страница кнопок: "quick", "edit", "more" или null — виден чек.</summary>
    public string? OpenedPage => _page;

    /// <summary>Главные кнопки в том порядке, как на экране (для тестов и клавиш).</summary>
    public IReadOnlyList<string> ButtonIds { get; private set; } = Array.Empty<string>();

    public Button? KeyButton(string id) => _keys.GetValueOrDefault(id);

    // ------------------------------------------------------------------ подписки

    private void Hook()
    {
        Unhook();
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is null)
            return;
        _hooked = vm;
        vm.Basket.PropertyChanged += OnBasketChanged;
        vm.Basket.Lines.CollectionChanged += OnLinesChanged;
        vm.Basket.CheckoutSucceeded += OnCheckoutSucceeded;
        vm.SideMenu.PropertyChanged += OnSideMenuChanged;
        CatalogCacheService.CatalogChanged += OnCatalogChanged;
        Tr.LanguageChanged += OnLanguageChanged;
    }

    private void Unhook()
    {
        if (_hooked is not { } vm)
            return;
        _hooked = null;
        vm.Basket.PropertyChanged -= OnBasketChanged;
        vm.Basket.Lines.CollectionChanged -= OnLinesChanged;
        vm.Basket.CheckoutSucceeded -= OnCheckoutSucceeded;
        vm.SideMenu.PropertyChanged -= OnSideMenuChanged;
        CatalogCacheService.CatalogChanged -= OnCatalogChanged;
        Tr.LanguageChanged -= OnLanguageChanged;
    }

    private void OnBasketChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BasketPanelViewModel.AddFlashVersion))
        {
            // добавили товар (скан, быстрый товар, «+») — выделяем его строку и показываем чек
            _selectedItemId = Vm?.Basket.LastAddedItemId ?? _selectedItemId;
            Dispatcher.UIThread.Post(() =>
            {
                ClosePage();
                SyncSelection();
            }, DispatcherPriority.Background);
            return;
        }
        if (e.PropertyName is nameof(BasketPanelViewModel.TotalDisplay) or nameof(BasketPanelViewModel.OrderDiscountValue)
            or nameof(BasketPanelViewModel.RoundingAdjustmentValue))
            Dispatcher.UIThread.Post(UpdateTotals, DispatcherPriority.Background);
    }

    private void OnLinesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            SyncSelection();
            UpdateTotals();
        }, DispatcherPriority.Background);

    private void OnCheckoutSucceeded(object? sender, EventArgs e) => Dispatcher.UIThread.Post(UpdateTotals, DispatcherPriority.Background);

    private void OnSideMenuChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SideMenuViewModel.CanViewReturn) or nameof(SideMenuViewModel.CanViewPayDebt) or nameof(SideMenuViewModel.IsShiftOpen)) || _rightsCheckQueued)
            return;
        // 2026-12-04: пересчёт прав шлёт уведомление и тогда, когда итог не меняется (скрытый раздел: «можно» и сразу «скрыт») —
        // перестраиваем один раз и только при настоящей перемене, иначе вид перестраивал бы себя без конца
        _rightsCheckQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rightsCheckQueued = false;
            if (Rights() != _builtRights)
                Rebuild();
        }, DispatcherPriority.Background);
    }

    private (bool, bool, bool) Rights() =>
        (Vm?.SideMenu.CanViewReturn == true, Vm?.SideMenu.CanViewPayDebt == true, Vm?.SideMenu.IsShiftOpen == true);

    private void OnCatalogChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _searchTiles = null;
            Rebuild();
        }, DispatcherPriority.Background);
    }

    private void OnLanguageChanged() => Dispatcher.UIThread.Post(Rebuild, DispatcherPriority.Background);

    private void SyncSelection()
    {
        if (Vm?.Basket is not { } basket)
            return;
        var line = basket.Lines.FirstOrDefault(l => l.ItemId == _selectedItemId) ?? basket.Lines.FirstOrDefault();
        if (!ReferenceEquals(LinesList.SelectedItem, line))
            LinesList.SelectedItem = line;
        if (line is not null)
            LinesList.ScrollIntoView(line);
    }

    /// <summary>Стрелки вверх/вниз — выбор строки чека.</summary>
    public bool MoveSelection(int delta)
    {
        if (_page is not null || Vm?.Basket is not { Lines.Count: > 0 } basket)
            return false;
        var index = SelectedLine is { } selected ? basket.Lines.IndexOf(selected) : -1;
        var next = Math.Clamp(index + delta, 0, basket.Lines.Count - 1);
        LinesList.SelectedItem = basket.Lines[next];
        LinesList.ScrollIntoView(basket.Lines[next]);
        return true;
    }

    // ------------------------------------------------------------------ построение

    /// <summary>Перечитать настройки и язык: кнопки, «Моя панель», открытая страница.</summary>
    public void Rebuild()
    {
        if (Vm is null)
            return;
        ExitText.Text = SimpleKassaActions.ExitTitle;
        AutomationProperties.SetName(ExitButton, SimpleKassaActions.ExitTitle);
        var newReceipt = SimpleKassaActions.Title(SimpleKassaRules.NewReceipt);
        AutomationProperties.SetName(NewReceiptButton, newReceipt);
        ToolTip.SetTip(NewReceiptButton, newReceipt);
        LayoutBarcodeInput.Watermark = T("Штрихкод или код", "Штрихкод же код", "Barcode or code", "Barkod veya kod", "Shtrix-kod yoki kod");
        AutomationProperties.SetName(LayoutBarcodeInput, LayoutBarcodeInput.Watermark);
        HeadName.Text = T("Наименование", "Аталышы", "Name", "Ürün adı", "Nomi");
        HeadPrice.Text = T("Цена", "Баасы", "Price", "Fiyat", "Narxi");
        HeadQuantity.Text = T("Кол-во", "Саны", "Qty", "Miktar", "Soni");
        HeadDiscount.Text = T("Скидка", "Арзандатуу", "Discount", "İndirim", "Chegirma");
        HeadSum.Text = T("Сумма", "Суммасы", "Total", "Tutar", "Summa");
        EmptyText.Text = T("Список пуст", "Тизме бош", "The list is empty", "Liste boş", "Ro'yxat bo'sh");
        TotalLabel.Text = T("ИТОГО", "ЖЫЙЫНТЫГЫ", "TOTAL", "TOPLAM", "JAMI");
        ReceivedLabel.Text = T("ПОЛУЧЕНО", "АЛЫНДЫ", "RECEIVED", "ALINAN", "OLINDI");
        ChangeLabel.Text = T("СДАЧА", "КАЙТАРЫМ", "CHANGE", "PARA ÜSTÜ", "QAYTIM");
        PanelTitle.Text = SimpleKassaActions.PanelTitle;
        PageCloseText.Text = "✕ " + T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish");
        AutomationProperties.SetName(PageCloseButton, PageCloseText.Text);

        _builtRights = Rights();
        BuildButtons();
        BuildPanel();
        if (_page is not null)
            RenderPage();
        UpdateTotals();
        SyncSelection();
    }

    private void BuildButtons()
    {
        _keys.Clear();
        ButtonGrid.Children.Clear();
        ButtonGrid.RowDefinitions.Clear();
        ButtonIds = SimpleKassaRules.NormalizeButtons(Settings.Buttons).Where(id => SimpleKassaActions.IsVisible(id, Vm)).ToList();
        var cells = SimpleKassaRules.Arrange(ButtonIds);
        var rows = cells.Count == 0 ? 0 : cells.Max(c => c.Row) + 1;
        for (var r = 0; r < rows; r++)
            ButtonGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        foreach (var cell in cells)
        {
            var button = BuildKey(cell.Id);
            Grid.SetRow(button, cell.Row);
            Grid.SetColumn(button, cell.Column);
            Grid.SetColumnSpan(button, cell.Span);
            button.Margin = new Thickness(3);
            ButtonGrid.Children.Add(button);
            _keys[cell.Id] = button;
        }
        ApplyKeyHeights();
        MarkOpenedPage();
    }

    private void ApplyKeyHeights()
    {
        if (ButtonGrid.RowDefinitions.Count == 0)
            return;
        // чем выше экран, тем крупнее кнопки; на низком (1024×768) — не меньше 52, чтобы чек оставался виден
        var height = Bounds.Height >= 820 ? 84d : Bounds.Height >= 680 ? 70d : 60d;
        if (ButtonGrid.RowDefinitions.Count >= 4)
            height -= 8;
        foreach (var b in ButtonGrid.Children.OfType<Button>())
            if (Math.Abs(b.Height - height) > 0.5 || double.IsNaN(b.Height))
                b.Height = height;
    }

    private Button BuildKey(string id)
    {
        var title = SimpleKassaActions.Title(id);
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (SimpleKassaActions.Sign(id) is { } sign)
            content.Children.Add(new TextBlock { Text = sign, Classes = { "sk-key-sign" } });
        else
            content.Children.Add(new TextBlock { Text = title, Classes = { "sk-key-title" } });
        if (Settings.ShowKeys)
        {
            var hint = SimpleKassaActions.KeyHint(Settings, id, _hotkeys, TakenByGroup);
            if (hint.Length > 0)
                content.Children.Add(new TextBlock { Text = hint, Classes = { "sk-key-hint" } });
        }

        var button = new Button { Content = content, Tag = id, Classes = { "sk-key" } };
        AutomationProperties.SetName(button, title);
        switch (id)
        {
            case SimpleKassaRules.Plus or SimpleKassaRules.Minus:
                button.Classes.Add("soft");
                break;
            case SimpleKassaRules.Delete:
                button.Classes.Add("danger");
                break;
            case SimpleKassaRules.Pay:
                button.Classes.Add("pay");
                break;
        }
        if (id == SimpleKassaRules.Pay)
            button.Command = Vm!.Basket.PayCommand; // доступность — как у «Оплатить» обычной кассы
        else
            button.Click += (_, _) => Execute(id, button);
        if (id == SimpleKassaRules.Cash)
            button.IsEnabled = Vm?.SideMenu.IsShiftOpen == true;
        return button;
    }

    private bool TakenByGroup(string key) => Vm?.Catalog.HasProductsInHotkeyGroup(key) == true;

    private void BuildPanel()
    {
        PanelGrid.Children.Clear();
        foreach (var item in SimpleKassaRules.NormalizePanel(Settings.Panel))
        {
            Button? button = null;
            if (item.Kind == SimpleKassaPanelItem.ProductKind)
            {
                var tile = LocalProductRepository.Instance.TryGetTileById(item.Id);
                button = ProductButton(tile?.Title ?? item.Title, tile?.PriceLine ?? "", tile);
                button.IsEnabled = tile is not null; // товара больше нет в каталоге — кнопка видна, но не нажимается
            }
            else if (SimpleKassaActions.IsVisible(item.Id, Vm))
            {
                button = ActionButton(item.Id);
            }
            if (button is null)
                continue;
            button.Padding = new Thickness(1, 2);
            button.Margin = new Thickness(3);
            button.Height = 76;
            PanelGrid.Children.Add(button);
        }
        PanelCard.IsVisible = PanelGrid.Children.Count > 0;
        FitPanelCaptions();
    }

    /// <summary>2026-12-04 (живая проверка): в узкой панели длинное слово подписи («Универсальный», «Чектердин») рвалось посередине —
    /// шрифт такой кнопки уменьшается ровно настолько, чтобы самое длинное слово влезло (не мельче 10).</summary>
    private void FitPanelCaptions()
    {
        // ширина подписи: две колонки панели за вычетом рамки и полей сетки (18) и полей, отступа и рамки кнопки с запасом (20)
        var room = (PanelCard.Width - 18) / 2 - 20;
        foreach (var button in PanelGrid.Children.OfType<Button>())
        {
            if (button.Content is not TextBlock { Text: { Length: > 0 } text } caption)
                continue;
            var face = new Typeface(button.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
            var longest = text.Split(' ').Max(word => new FormattedText(word, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 13, Brushes.Black).Width);
            caption.FontSize = longest > room ? Math.Max(10, 13 * room / longest - 0.25) : 13;
        }
    }

    private void UpdateTotals()
    {
        if (Vm?.Basket is not { } basket)
            return;
        TotalValue.Text = basket.TotalDisplay;
        // «Получено» и «Сдача» — по прошлой оплате, пока новый чек пуст
        var last = basket.IsEmpty ? basket.LastSale : null;
        ReceivedValue.Text = MoneyText.Som(last?.CashReceived ?? 0);
        ChangeValue.Text = MoneyText.Som(last?.ChangeDue ?? 0);
        var notes = new List<string>();
        if (last is not null)
            notes.Add(T("Прошлый чек", "Мурунку чек", "Last receipt", "Önceki fiş", "Oldingi chek") + ": " + MoneyText.Som(last.Total));
        if (basket.HasOrderDiscount)
            notes.Add(basket.OrderDiscountText + " " + basket.OrderDiscountValue);
        if (basket.HasRoundingAdjustment)
            notes.Add(basket.RoundingAdjustmentText + " " + basket.RoundingAdjustmentValue);
        TotalNote.Text = string.Join(" · ", notes);
        TotalNote.IsVisible = notes.Count > 0;
    }

    protected override void OnNarrowChanged(bool narrow, bool shortScreen)
    {
        if (TotalsCard is null)
            return;
        ((Grid)TotalsCard.Parent!).ColumnDefinitions[0].Width = new GridLength(narrow ? 244 : 290);
        PanelCard.Width = narrow ? 236 : 268;
        CodeField.Width = narrow ? 200 : 260;
        FitPanelCaptions();
    }

    // ------------------------------------------------------------------ действия

    /// <summary>Клавиша главной кнопки (в том числе F1–F12). true — нажатие наше.</summary>
    public bool TryHandleKey(KeyEventArgs e, bool inTextBox)
    {
        foreach (var id in ButtonIds)
        {
            var gesture = SimpleKassaRules.KeyFor(Settings, id);
            if (!PosHotkeyService.Matches(e, gesture))
                continue;
            var function = PosHotkeyService.IsBareFunctionKey(gesture);
            if (function && TakenByGroup(gesture))
                return false; // группа быстрых товаров на этой клавише важнее, как у F1 и F5
            if (inTextBox && !function && PosHotkeyService.IsPlainGesture(gesture))
                return false;
            Execute(id, KeyButton(id));
            return true;
        }
        return false;
    }

    /// <summary>Выполнить действие кнопки. <paramref name="source"/> — нажатая кнопка (нужна «Удалить»: подтверждение вторым нажатием на ней).</summary>
    public void Execute(string id, Button? source = null)
    {
        if (Vm is not { } vm || !SimpleKassaActions.IsVisible(id, vm))
            return;
        var basket = vm.Basket;
        switch (id)
        {
            case SimpleKassaRules.Quick:
                TogglePage(QuickPage);
                break;
            case SimpleKassaRules.Edit:
                if (_page != EditPage && SelectedLine is null)
                    NoLine();
                else
                    TogglePage(EditPage);
                break;
            case SimpleKassaRules.More:
                if (_page != MorePage)
                    vm.SideMenu.RefreshEntitlements(); // права и «Показывать разделы» — как при открытии меню (не из построения страницы)
                TogglePage(MorePage);
                break;
            case SimpleKassaRules.Quantity:
                ClosePage();
                _ = ChangeQuantityAsync();
                break;
            case SimpleKassaRules.Plus:
                ClosePage();
                Step(+1);
                break;
            case SimpleKassaRules.Minus:
                ClosePage();
                Step(-1);
                break;
            case SimpleKassaRules.Delete:
                DeleteSelected(source);
                break;
            case SimpleKassaRules.Defer:
                // чек есть — отложить; чек пуст — список отложенных, чтобы вернуть
                Leave(basket.HasItems ? basket.DeferCartCommand : basket.OpenDeferredCartsCommand);
                break;
            case SimpleKassaRules.Universal:
                Leave(basket.AddCustomItemCommand);
                break;
            case SimpleKassaRules.Pay:
                Leave(basket.PayCommand);
                break;
            case SimpleKassaRules.Discount:
                Leave(basket.ApplyOrderDiscountCommand);
                break;
            case SimpleKassaRules.Wholesale:
                Leave(basket.WholesaleAllCommand);
                break;
            case SimpleKassaRules.NewReceipt:
                Leave(basket.NewReceiptCommand);
                break;
            case SimpleKassaRules.ClearReceipt:
                Leave(basket.DeleteReceiptCommand);
                break;
            case SimpleKassaRules.DeferredList:
                Leave(basket.OpenDeferredCartsCommand);
                break;
            case SimpleKassaRules.Restore:
                Leave(basket.RestoreLastHeldReceiptCommand);
                break;
            case SimpleKassaRules.PayDebt:
                Leave(vm.SideMenu.NavigatePayDebtCommand);
                break;
            case SimpleKassaRules.Return:
                Leave(vm.SideMenu.NavigateReturnCommand);
                break;
            case SimpleKassaRules.History:
                Leave(vm.SideMenu.NavigateReceiptHistoryCommand);
                break;
            case SimpleKassaRules.Cash:
                Leave(vm.SideMenu.OpenCashOperationCommand);
                break;
            case SimpleKassaRules.LastReceipt:
                ClosePage();
                _ = BasketExtraActions.PrintLastReceiptAsync(this, basket);
                break;
            case SimpleKassaRules.WriteOff:
                ClosePage();
                _ = BasketExtraActions.WriteOffAsync(this, basket);
                break;
        }
    }

    private void Leave(ICommand command, object? parameter = null)
    {
        ClosePage();
        if (command.CanExecute(parameter))
            command.Execute(parameter);
    }

    private void Say(string text)
    {
        if (Vm?.Basket is { } basket)
            basket.CartMessage = text;
    }

    private void NoLine() => Say(T("Сначала добавьте товар в чек.", "Адегенде чекке товар кошуңуз.", "Add a product to the receipt first.",
        "Önce fişe ürün ekleyin.", "Avval chekka mahsulot qo'shing."));

    private void Step(int delta)
    {
        if (SelectedLine is not { } line || Vm?.Basket is not { } basket)
        {
            NoLine();
            return;
        }
        var command = delta > 0 ? basket.IncreaseQuantityCommand : basket.DecreaseQuantityCommand;
        if (command.CanExecute(line))
            command.Execute(line);
        else if (delta < 0)
            Say(T("Меньше нельзя. Чтобы убрать товар, нажмите «Удалить».", "Мындан аз болбойт. Товарды алып салуу үчүн «Өчүрүү» баскычын басыңыз.",
                "Cannot go lower. To remove the product, press “Delete”.", "Daha az olamaz. Ürünü çıkarmak için «Sil» düğmesine basın.",
                "Bundan kam bo'lmaydi. Mahsulotni olib tashlash uchun «O'chirish» tugmasini bosing."));
        else
            Say(T("Для этой строки «+» недоступен — нажмите «Количество».", "Бул сап үчүн «+» жеткиликсиз — «Саны» баскычын басыңыз.",
                "“+” is not available for this line — press “Quantity”.", "Bu satırda «+» kullanılamaz — «Miktar» düğmesine basın.",
                "Bu qatorda «+» ishlamaydi — «Miqdor» tugmasini bosing."));
    }

    /// <summary>Удаление выделенной строки — теми же двумя нажатиями и той же командой (права, причина, код), что в остальных видах кассы.</summary>
    private void DeleteSelected(Button? source)
    {
        if (SelectedLine is not { } line)
        {
            NoLine();
            return;
        }
        if (source is null)
            return;
        source.DataContext = line;
        LayoutCartDelete.OnClick(source);
    }

    private async Task ChangeQuantityAsync()
    {
        if (SelectedLine is not { } line || Vm?.Basket is not { } basket)
        {
            NoLine();
            return;
        }
        if (Window is not { } window)
            return;
        // правила приёма количества — в SetQuantityCommand (целое у штучного, шаг метров, остаток); здесь только набор цифр
        var rule = line.IsWeight
            ? new QuantityRule("kg", 0.001m, 0.1m, 3)
            : (line.SalePackageId is null ? QuantityRules.ForUnit(line.Unit) : null) ?? new QuantityRule("pcs", 0.001m, 1m, 3);
        var itemId = line.ItemId;
        var dialog = new QuantityPadDialog(line.Title, line.UnitPrice.ToString(CultureInfo.InvariantCulture), line.Unit, rule);
        if (await PosDialogHost.ShowModalAsync(dialog, window).ConfigureAwait(true) != true)
            return;
        // пока окно было открыто, чек мог пересобраться — берём строку заново по её номеру
        if (basket.Lines.FirstOrDefault(l => l.ItemId == itemId) is not { } current)
            return;
        current.QuantityInput = MoneyText.Weight(dialog.Quantity); // 2026-12-05: общий форматтер, разбор принимает запятую
        if (current.SetQuantityCommand?.CanExecute(current) == true)
            current.SetQuantityCommand.Execute(current);
    }

    private void PickProduct(CatalogProductTileVm product)
    {
        ClosePage();
        if (Vm?.Catalog.SelectProductCommand is { } select && select.CanExecute(product))
            select.Execute(product);
    }

    private void Exit_Click(object? sender, RoutedEventArgs e) => Window?.SetSimpleKassa(false);

    // ------------------------------------------------------------------ страницы вместо чека

    private void TogglePage(string page)
    {
        if (_page == page)
        {
            ClosePage();
            return;
        }
        _page = page;
        _searchTiles = null;
        RenderPage();
        ReceiptCard.IsVisible = false;
        PageCard.IsVisible = true;
        MarkOpenedPage();
    }

    /// <summary>Закрыть страницу кнопок и вернуть чек. false — страница и так не открыта.</summary>
    public bool ClosePage()
    {
        if (_page is null)
            return false;
        var searchHadFocus = PageBody.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsFocused);
        _page = null;
        _searchTiles = null;
        PageBody.Children.Clear();
        PageCard.IsVisible = false;
        ReceiptCard.IsVisible = true;
        MarkOpenedPage();
        if (searchHadFocus)
            Window?.Focus(); // фокус возвращается сканеру
        Dispatcher.UIThread.Post(SyncSelection, DispatcherPriority.Background);
        return true;
    }

    private void ClosePage_Click(object? sender, RoutedEventArgs e) => ClosePage();

    /// <summary>Ctrl+F («Быстрый поиск товара») — страница быстрых товаров с курсором в поиске.</summary>
    public void OpenSearch()
    {
        if (_page != QuickPage)
            TogglePage(QuickPage);
        Dispatcher.UIThread.Post(() => PageBody.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus(), DispatcherPriority.Background);
    }

    private void MarkOpenedPage()
    {
        foreach (var (id, button) in _keys)
            button.Classes.Set("active", id == _page);
    }

    private void RenderPage()
    {
        PageBody.Children.Clear();
        switch (_page)
        {
            case QuickPage:
                RenderQuick();
                break;
            case EditPage:
                RenderEdit();
                break;
            case MorePage:
                RenderMore();
                break;
        }
    }

    private void RenderQuick()
    {
        PageTitle.Text = SimpleKassaActions.Title(SimpleKassaRules.Quick);
        // имя ProductSearchBox — как у поиска каталога: скан в это поле уходит в чек, Esc его очищает
        var search = new TextBox
        {
            Name = "ProductSearchBox", MinHeight = 44, FontSize = 15, VerticalContentAlignment = VerticalAlignment.Center,
            Watermark = T("Найти товар: название, штрихкод, код", "Товар издөө: аты, штрихкод, код", "Find a product: name, barcode, code",
                "Ürün ara: ad, barkod, kod", "Mahsulot qidirish: nomi, shtrix-kod, kod"),
        };
        AutomationProperties.SetName(search, search.Watermark);
        search.InnerRightContent = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(null, size: 44) { Name = "SearchCameraButton", Margin = new Thickness(4, 0, 0, 0) }; // 2026-12-13: камера — как скан сканера
        var results = new StackPanel { Spacing = 8 };
        search.TextChanged += (_, _) => FillQuick(results, search.Text);
        PageBody.Children.Add(search);
        PageBody.Children.Add(results);
        FillQuick(results, "");
    }

    private void FillQuick(StackPanel results, string? query)
    {
        results.Children.Clear();
        if (Vm is not { } vm)
            return;
        if (!string.IsNullOrWhiteSpace(query))
        {
            _searchTiles ??= LocalProductRepository.Instance.LoadAllTiles();
            var found = NurMarketKassa.Core.Application.SearchMatch.Products(_searchTiles, query).Take(40).ToList();
            if (found.Count == 0)
                results.Children.Add(Note(T("Ничего не найдено.", "Эч нерсе табылган жок.", "Nothing found.", "Hiçbir şey bulunamadı.", "Hech narsa topilmadi.")));
            else
                results.Children.Add(Tiles(found.Select(p => (Control)ProductButton(p.Title, p.PriceLine, p))));
            return;
        }

        // 2026-12-20 (ТЗ «Мясной отдел», М1): плитки «Наборы» — первыми на странице «Быстрые товары»; нажатие открывает окно набора. Без модуля плиток нет.
        if (MeatCounterFeature.IsAvailable && MeatSets.Load().Where(s => s.Lines.Count > 0).ToList() is { Count: > 0 } meatSets)
        {
            results.Children.Add(Caption(T("Наборы", "Топтомдор", "Sets", "Setler", "To'plamlar")));
            results.Children.Add(Tiles(meatSets.Select(s => (Control)Tile(s.Name, () =>
            {
                ClosePage();
                MeatSetLauncher.OpenSetAsync(this, Vm?.Basket, s.Id).FireAndForget("Мясной отдел: набор (простая касса)");
            }))));
        }

        var groups = Enumerable.Range(1, 12).Select(i => "F" + i).Where(TakenByGroup).ToList();
        if (groups.Count > 0)
        {
            results.Children.Add(Caption(T("Группы товаров", "Товар топтору", "Product groups", "Ürün grupları", "Mahsulot guruhlari")));
            results.Children.Add(Tiles(groups.Select(g => (Control)Tile(T("Группа ", "Топ ", "Group ", "Grup ", "Guruh ") + g, () =>
            {
                ClosePage();
                Window?.OpenHotkeyGroup(g);
            }))));
        }

        var quick = vm.Basket.QuickProducts.ToList();
        if (quick.Count > 0)
        {
            results.Children.Add(Caption(vm.Basket.QuickProductsTitle));
            results.Children.Add(Tiles(quick.Select(p => (Control)ProductButton(p.Title, p.PriceLine, p))));
        }
        else if (groups.Count == 0)
        {
            results.Children.Add(Note(T("Быстрых товаров пока нет: отметьте товары звёздочкой в каталоге или добавьте их на «Мою панель». Сейчас найдите товар в поле выше.",
                "Ыкчам товарлар азырынча жок: каталогдо товарларды жылдызча менен белгилеңиз же «Менин панелиме» кошуңуз. Азыр товарды жогорку талаадан издеңиз.",
                "No quick products yet: star products in the catalog or add them to “My panel”. For now, search in the field above.",
                "Henüz hızlı ürün yok: katalogda ürünleri yıldızlayın veya «Panelim»e ekleyin. Şimdilik yukarıdaki alandan arayın.",
                "Tezkor mahsulotlar hali yo'q: katalogda mahsulotlarni yulduzcha bilan belgilang yoki «Mening panelim»ga qo'shing. Hozircha yuqoridagi maydondan qidiring.")));
        }
    }

    private void RenderEdit()
    {
        if (SelectedLine is not { } line || Vm is not { } vm)
        {
            PageTitle.Text = SimpleKassaActions.Title(SimpleKassaRules.Edit);
            return;
        }
        PageTitle.Text = line.NumberedTitle;
        PageBody.Children.Add(Note(line.QuantityDisplay + " × " + MoneyText.Som(line.UnitPrice) + " = " + MoneyText.Som(line.LineTotal)
                                   + (line.HasDiscount ? " · " + line.DiscountDisplayText : "")));
        var tiles = new List<Control> { Tile(SimpleKassaActions.Title(SimpleKassaRules.Quantity), () => Execute(SimpleKassaRules.Quantity)) };
        if (Window is { } window && window.CanOfferLinePrice(line))
            tiles.Add(Tile(T("Цена в чеке", "Чектеги баа", "Price in receipt", "Fişteki fiyat", "Chekdagi narx"), () =>
            {
                ClosePage();
                _ = window.ChangeLinePriceAsync(line);
            }));
        tiles.Add(Tile(T("Скидка на позицию", "Позицияга арзандатуу", "Line discount", "Satır indirimi", "Qator chegirmasi"), () => Leave(line.DiscountCommand!, line)));
        if (line.CanWholesale && line.WholesaleCommand is { } wholesale)
            tiles.Add(Tile(line.WholesaleButtonText, () => Leave(wholesale, line)));
        if (line.ShowHaggle && line.HaggleCommand is { } haggle)
            tiles.Add(Tile(T("Торг", "Соодалашуу", "Haggle", "Pazarlık", "Savdolashish"), () => Leave(haggle, line)));
        if (line.CanPickCarcass && line.CarcassCommand is { } carcass) // 2026-12-19 («Учёт мяса по тушам»): выбор туши для списания
            tiles.Add(Tile(line.CarcassButtonText, () => Leave(carcass, line)));
        if (line.IsWeight && line.WeighCommand is { } weigh)
            tiles.Add(Tile(T("Взвесить", "Таразага тартуу", "Weigh", "Tart", "Tortish"), () => Leave(weigh, line)));
        if (line.CanChangeVariant && line.ChangeVariantCommand is { } variant)
            tiles.Add(Tile(T("Другой вариант", "Башка вариант", "Change variant", "Başka seçenek", "Boshqa variant"), () => Leave(variant, line)));
        if (Window is { } host && host.CanOpenProductCard(line))
            tiles.Add(Tile(T("Карточка товара", "Товардын карточкасы", "Product card", "Ürün kartı", "Mahsulot kartasi"), () =>
            {
                ClosePage();
                _ = host.OpenProductCardAsync(line);
            }));
        var delete = Tile(SimpleKassaActions.Title(SimpleKassaRules.Delete), null);
        delete.Classes.Add("danger");
        delete.Click += (_, _) => DeleteLineFromPage(delete, line);
        tiles.Add(delete);
        PageBody.Children.Add(Tiles(tiles));
    }

    private void DeleteLineFromPage(Button button, CartLineItemVm line)
    {
        button.DataContext = line;
        LayoutCartDelete.OnClick(button);
    }

    private void RenderMore()
    {
        if (Vm is not { } vm)
            return;
        PageTitle.Text = SimpleKassaActions.Title(SimpleKassaRules.More);
        var onRow = ButtonIds.ToHashSet();
        // сюда попадает всё, чего нет в главном ряду (в том числе снятые с него главные кнопки)
        var rest = SimpleKassaRules.AllActions
            .Where(id => !onRow.Contains(id) && id is not (SimpleKassaRules.Pay or SimpleKassaRules.More or SimpleKassaRules.Plus or SimpleKassaRules.Minus))
            .Where(id => SimpleKassaActions.IsVisible(id, vm));
        var tiles = rest.Select(id => (Control)ActionButton(id)).ToList();
        if (vm.SideMenu.ShowRental)
            tiles.Add(Tile(ResText("csh.menu.rental", T("Прокат", "Прокат", "Rental", "Kiralama", "Prokat")), () =>
            {
                ClosePage();
                BasketExtraActions.Rental(Vm?.Basket);
            }));
        if (vm.Basket.ShowSchoolLists)
            tiles.Add(Tile(T("Списки к школе", "Мектепке тизмелер", "School lists", "Okul listeleri", "Maktab ro'yxatlari"), () =>
            {
                ClosePage();
                SchoolLists_Click(this, new RoutedEventArgs());
            }));
        if (vm.Basket.ShowInvoiceFromReceipt)
            tiles.Add(Tile(T("Счёт из чека", "Чектен эсеп", "Invoice from receipt", "Fişten fatura", "Chekdan hisob"), () =>
            {
                ClosePage();
                InvoiceFromReceipt_Click(this, new RoutedEventArgs());
            }));
        // 2026-12-04: «Настроить кнопки» и «Обычная касса» — в общей сетке, чтобы на 1024×768 страница помещалась без прокрутки
        tiles.Add(Tile(SimpleKassaActions.SetupTitle, () =>
        {
            ClosePage();
            Window?.OpenSimpleKassaSetup();
        }));
        tiles.Add(Tile(SimpleKassaActions.ExitTitle, () => Window?.SetSimpleKassa(false)));
        PageBody.Children.Add(Tiles(tiles));
    }

    private static WrapPanel Tiles(IEnumerable<Control> items)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var item in items)
        {
            item.Width = 176;
            item.Height = 76;
            item.Margin = new Thickness(0, 0, 8, 8);
            panel.Children.Add(item);
        }
        return panel;
    }

    private static Button Tile(string title, Action? action)
    {
        var button = new Button { Content = new TextBlock { Text = title, Classes = { "sk-key-title" } }, Classes = { "sk-key" } };
        AutomationProperties.SetName(button, title);
        if (action is not null)
            button.Click += (_, _) => action();
        return button;
    }

    private Button ActionButton(string id)
    {
        var button = Tile(SimpleKassaActions.Title(id), null);
        button.Tag = id;
        if (id == SimpleKassaRules.Delete)
            button.Classes.Add("danger");
        button.Click += (_, _) => Execute(id, button);
        if (id == SimpleKassaRules.Cash)
            button.IsEnabled = Vm?.SideMenu.IsShiftOpen == true;
        return button;
    }

    private Button ProductButton(string title, string price, CatalogProductTileVm? tile)
    {
        var name = new TextBlock { Text = title, Classes = { "sk-key-title" }, FontSize = 13 };
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { name } };
        if (price.Length > 0)
            content.Children.Add(new TextBlock { Text = MoneyText.SomFromText(price), Classes = { "sk-key-hint" }, FontSize = 12 }); // 2026-12-04: «45,00 сом», как в чеке
        var button = new Button { Content = content, Classes = { "sk-key" } };
        AutomationProperties.SetName(button, title);
        ToolTip.SetTip(button, title);
        if (tile is not null)
            button.Click += (_, _) => PickProduct(tile);
        return button;
    }

    private TextBlock Caption(string text) => new() { Text = text, Classes = { "lx-caption" }, Margin = new Thickness(0, 4, 0, 0) };

    private TextBlock Note(string text)
    {
        var block = new ThemedText("NurFontBody") { Text = text, TextWrapping = TextWrapping.Wrap }; // 2026-12-16: размер шрифта — токен темы (число совпадает), см. FontSizeRatchetTests
        block.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BrushTextSoft"));
        return block;
    }
}
