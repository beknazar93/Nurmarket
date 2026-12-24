using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.Main.Controls;

public partial class BasketPanelView : UserControl
{
    public BasketPanelView()
    {
        InitializeComponent();
        _fullLineTemplate = CartLinesList.ItemTemplate;
        ApplyLineTemplate(); // 2026-12-12: «Слабое устройство» — облегчённая строка чека
        DataContextChanged += (_, _) =>
        {
            HookLines();
            HookViewModel();
        };
        // 2026-10-20, живая проверка: «Отложить ч…» и подсказка поля кода не помещались на 1296 точек — короткие
        // подписи здесь (полный текст «Отложить чек» остаётся в подсказке кнопки).
        ApplyShortLabels();
        AttachedToVisualTree += (_, _) =>
        {
            Tr.LanguageChanged -= OnLanguageChanged;
            Tr.LanguageChanged += OnLanguageChanged;
            ApplyShortLabels();
            UpdatePayKeyBadge();
        };
        DetachedFromVisualTree += (_, _) => Tr.LanguageChanged -= OnLanguageChanged;
        // 2026-10-20 (живой аудит кассы, К10): «Ещё» — всплывающее окно; нажатая в нём кнопка закрывает его (до своей команды).
        MoreActionsContent.AddHandler(Button.ClickEvent, (_, _) =>
        {
            if (DataContext is BasketPanelViewModel vm)
                vm.IsMoreActionsVisible = false;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // 2026-11-06 (В7, Д4-03): признак «одна строка Скан или поиск» (файл single-input-row.on в %LOCALAPPDATA%\NurMarketKassa) — нижняя строка ввода чека скрыта,
        // код и название вводятся в поиск каталога (там Enter добавляет в чек, см. CatalogPanelView). Без файла — строка на месте, как раньше.
        if (KassaMainViewRules.SingleInputRowEnabled() && !DeviceForm.AndroidLayout) // 2026-12-11: AndroidLayout — и в снимках UI-тестов; 2026-11-13 (Н-2): на Android нижняя строка остаётся — в ней кнопка камеры-сканера
            CartEntryRow.IsVisible = false;
        // 2026-12-10 (аудит Android, п. 2.3): на терминале 1366×768 / FHD «Быстрые товары» в пустом чеке уходили под строку ввода — большой значок и подсказка «Отсканируйте товар»
        // съедали место. Пока места мало, остаются заголовок и быстрые товары (значок и подсказка скрываются; запас на границе — чтобы не мигало).
        // 2026-12-11 (повтор аудита Android 11.12, п. 2): на Android-терминале при ширине чека ≥ 480 строки — в одну линию (стили «.shortscreen ListBox.cart-list.oneline …» в BasketPanelView.axaml).
        // 2026-12-23 (аудит №4 кассы, п. 8, А-1): и в Windows — на низком экране (класс окна «shortscreen», 1024×600) было видно 3,5 строки чека. Стили «.oneline» действуют
        // только вместе с «.shortscreen», поэтому обычная высота не меняется. Полное название — по нажатию на строку (выбранная строка показывает название в две строки).
        // Порог 480 и в Windows: на 1024×600 чек шириной ~470 — в одну линию от названия оставалось ~8 букв («#14. Стир…»), проверено снимком; там — «compactrow» (ниже).
        // 2026-12-23 (аудит №5 кассы, А-1): а уже 480 (Windows 1024×600) — класс «compactrow»: невыбранная строка в одну линию «название · 2× · сумма» без кнопок,
        // выбранная — прежние две линии с кнопками. Стили «.compactrow» тоже действуют только с «.shortscreen» (порог по высоте окна), на 1366×768 ничего не меняется.
        CartLinesList.SizeChanged += (_, e) =>
        {
            CartLinesList.Classes.Set("oneline", e.NewSize.Width >= 480);
            CartLinesList.Classes.Set("compactrow", e.NewSize.Width < 480 && !DeviceForm.AndroidLayout);
        };
        if (DeviceForm.AndroidLayout)
            EmptyCartScroll.SizeChanged += (_, e) =>
            {
                var tight = EmptyCartIcon.IsVisible ? e.NewSize.Height < 400 : e.NewSize.Height < 470;
                if (tight == !EmptyCartIcon.IsVisible)
                    return;
                EmptyCartIcon.IsVisible = !tight;
                EmptyCartHint.IsVisible = !tight;
            };
    }

    private void OnLanguageChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        ApplyShortLabels();
        UpdatePayKeyBadge();
    });

    // ── 2026-11-06 (В7): связь вида с моделью чека — «Вернуть» после очистки (Д4-40), подсветка добавленной строки (Д4-06), значок клавиши на «Оплатить» (Д4-05) ──

    private BasketPanelViewModel? _vm;
    private Window? _hostWindow;
    private bool _attached;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        UserPreferences.LowPerformanceModeChanged -= OnLowPerformanceModeChanged;
        UserPreferences.LowPerformanceModeChanged += OnLowPerformanceModeChanged;
        ApplyLineTemplate(); // режим мог смениться, пока вид не был на экране
        LayoutUpdated -= OnLayoutUpdatedCheck;
        LayoutUpdated += OnLayoutUpdatedCheck;
        if (_hostWindow is not null)
            _hostWindow.Activated -= OnHostActivated;
        _hostWindow = e.Root as Window;
        if (_hostWindow is not null)
            _hostWindow.Activated += OnHostActivated;
        UpdatePayKeyBadge();
        UpdateUiReady();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        UserPreferences.LowPerformanceModeChanged -= OnLowPerformanceModeChanged;
        HideLineMenu();
        LayoutUpdated -= OnLayoutUpdatedCheck;
        if (_hostWindow is not null)
            _hostWindow.Activated -= OnHostActivated;
        _hostWindow = null;
        UpdateUiReady();
        base.OnDetachedFromVisualTree(e);
    }

    // IsEffectivelyVisible в Avalonia 11.2 — не свойство с событием, поэтому проверяем после каждой раскладки (одно сравнение bool; смена раскладки кассы всегда даёт проход раскладки).
    private void OnLayoutUpdatedCheck(object? sender, EventArgs e) => UpdateUiReady();

    // Кассир мог сменить клавишу оплаты в «Горячих» — после возврата в окно значок обновляется.
    private void OnHostActivated(object? sender, EventArgs e) => UpdatePayKeyBadge();

    private void HookViewModel()
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnBasketPropertyChanged;
            // Старая модель больше не показывается этим видом: «Очистить чек» у неё снова спрашивает, подсветки нет.
            _vm.ClearUndoUiReady = false;
            _vm.AddFlashUiReady = false;
        }
        _vm = DataContext as BasketPanelViewModel;
        if (_vm is not null)
            _vm.PropertyChanged += OnBasketPropertyChanged;
        UpdateUiReady();
        UpdateUndoCountdown();
        UpdateDeferColumn();
    }

    /// <summary>2026-12-11 (схема «Старта»): когда «Отложить» скрыта (не куплены «Долги Pro»), её столбец и отступ схлопываются — остальные три кнопки делят ряд, без пустой ячейки.</summary>
    private void UpdateDeferColumn()
    {
        if (MainActionsRow is not { ColumnDefinitions.Count: >= 2 } row)
            return;
        var show = _vm?.CanHoldReceipt ?? true;
        row.ColumnDefinitions[0].Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        row.ColumnDefinitions[1].Width = new GridLength(show ? 8 : 0);
    }

    /// <summary>Вид «готов» только пока он на экране (виден и в дереве окна): модель чека общая для всех раскладок, и в других раскладках плашки «Вернуть» и подсветки нет —
    /// там «Очистить чек» по-прежнему спрашивает «Очистить текущий чек?» (стереть чек без возврата одним нажатием нельзя).</summary>
    private void UpdateUiReady()
    {
        if (_vm is null)
            return;
        var ready = _attached && IsEffectivelyVisible;
        _vm.ClearUndoUiReady = ready;
        _vm.AddFlashUiReady = ready;
    }

    private void OnBasketPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BasketPanelViewModel.IsClearUndoVisible):
                Dispatcher.UIThread.Post(UpdateUndoCountdown);
                break;
            case nameof(BasketPanelViewModel.AddFlashVersion):
                Dispatcher.UIThread.Post(FlashAddedLine);
                break;
            case nameof(BasketPanelViewModel.CanHoldReceipt):
                Dispatcher.UIThread.Post(UpdateDeferColumn);
                break;
        }
    }

    // «Вернуть (5)» — число секунд убывает, пока плашка видна. Окно — BasketPanelViewModel.ClearUndoWindow (5 с).
    private DispatcherTimer? _undoTimer;
    private DateTime _undoShownUtc;

    private void UpdateUndoCountdown()
    {
        if (_vm is { IsClearUndoVisible: true })
        {
            _undoShownUtc = DateTime.UtcNow;
            RefreshUndoLabel();
            _undoTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _undoTimer.Tick -= OnUndoTick;
            _undoTimer.Tick += OnUndoTick;
            _undoTimer.Start();
        }
        else
        {
            _undoTimer?.Stop();
        }
    }

    private void OnUndoTick(object? sender, EventArgs e) => RefreshUndoLabel();

    private void RefreshUndoLabel()
    {
        if (_vm is null)
            return;
        var left = KassaMainViewRules.UndoSecondsLeft(_undoShownUtc, BasketPanelViewModel.ClearUndoWindow, DateTime.UtcNow);
        ClearUndoLabel.Text = KassaMainViewRules.UndoButtonLabel(_vm.UndoClearText, left);
    }

    /// <summary>Подсветка строки, которую только что добавили или у которой выросло количество (модель говорит какая: LastAddedItemId). Повторный скан — ещё и «× N» цветом.</summary>
    private void FlashAddedLine()
    {
        var vm = _vm;
        if (vm is null || string.IsNullOrEmpty(vm.LastAddedItemId))
            return;
        var id = vm.LastAddedItemId;
        var repeat = vm.LastAddedWasRepeat;
        var index = -1;
        for (var i = 0; i < vm.Lines.Count; i++)
        {
            if (string.Equals(vm.Lines[i].ItemId, id, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        if (index < 0)
            return;
        if (!TryFlashRow(index, repeat))
        {
            // Строка вне экрана (повторный скан товара из середины длинного чека) — показываем её и подсвечиваем, когда она появится.
            CartLinesList.ScrollIntoView(index);
            Dispatcher.UIThread.Post(() => TryFlashRow(index, repeat), DispatcherPriority.Background);
        }
    }

    private bool TryFlashRow(int index, bool repeat)
    {
        if (CartLinesList.ContainerFromIndex(index) is not { } container
            || container.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("cart-line")) is not { } row)
            return false;
        FlashRow(row, repeat);
        return true;
    }

    /// <summary>Подсветка на 0,7 с; меняется только цвет (класс fresh / fresh-repeat), размер строки не трогаем. Токен защищает от раннего снятия, если подсветили второй раз подряд.</summary>
    private static void FlashRow(Border row, bool repeat)
    {
        var token = new object();
        row.Tag = token;
        row.Classes.Add("fresh");
        if (repeat)
            row.Classes.Add("fresh-repeat");
        DispatcherTimer.RunOnce(() =>
        {
            if (!ReferenceEquals(row.Tag, token))
                return;
            row.Classes.Remove("fresh");
            row.Classes.Remove("fresh-repeat");
        }, TimeSpan.FromMilliseconds(700));
    }

    /// <summary>Значок клавиши на «Оплатить»: назначенная в «Горячих» клавиша действия «Оплата» (по умолчанию Enter). Пусто (назначение снято) и на Android — значка нет.</summary>
    private void UpdatePayKeyBadge()
    {
        var text = "";
        try
        {
            var gesture = new PosHotkeyService().GetGesture(PosHotkeyAction.Pay);
            if (!string.IsNullOrWhiteSpace(gesture))
                text = PosHotkeyService.Display(gesture);
        }
        catch
        {
            // подсказка клавиши не должна мешать продаже — без значка
        }
        PayKeyBadgeText.Text = text;
        PayKeyBadge.IsVisible = text.Length > 0 && !DeviceForm.AndroidLayout;
    }

    private void ApplyShortLabels()
    {
        DeferLabel.Text = Tr.T("Отложить", "Калтыруу", "Hold", "Beklet", "Kechiktirish");
        // 2026-10-23 (аудит, круг 7): на 1024 px «Код или название то…» обрезалось — подсказка ещё короче, полная — во всплывающей подсказке.
        BarcodeInputBox.Watermark = Tr.T("Код или название", "Код же аты", "Code or name", "Kod veya ad", "Kod yoki nom");
        ToolTip.SetTip(BarcodeInputBox, Tr.T("Код или название товара", "Товардын коду же аты", "Product code or name", "Ürün kodu veya adı", "Mahsulot kodi yoki nomi"));
    }

    // 2026-10-20, живая проверка (большой чек): строки чека больше не пересоздаются на каждый скан (вставляется
    // только новая строка сверху), и список, прокрутка которого «держится» за видимые строки, уезжал от новой
    // строки — сверху её не было видно. Новая строка сверху — список показывает её, как раньше.
    private System.Collections.ObjectModel.ObservableCollection<CartLineItemVm>? _lines;

    private void HookLines()
    {
        if (_lines is not null)
            _lines.CollectionChanged -= OnLinesChanged;
        _lines = (DataContext as BasketPanelViewModel)?.Lines;
        if (_lines is not null)
            _lines.CollectionChanged += OnLinesChanged;
    }

    /// <summary>2026-11-29: строка, выделенная кассиром в списке чека (нажатием по строке); клавиши «−» и Delete работают по ней (MainWindow.SelectedCartLine).</summary>
    public CartLineItemVm? SelectedLine => CartLinesList.SelectedItem as CartLineItemVm;

    private void OnLinesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        SyncLineMenu();
        if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add || e.NewStartingIndex != 0)
            return;
        // 2026-11-29: пробит новый товар — выделение старой строки снимаем: клавиша «−» относится к новому товару, как раньше, а не к строке, на которую нажали давно.
        CartLinesList.SelectedItem = null;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_lines is { Count: > 0 })
                CartLinesList.ScrollIntoView(0);
            // 2026-11-05 (аудит №4, Д4-06): добавленную строку подсвечиваем на 0,7 с — при скане подряд видно, что товар пробился и какой.
            if (CartLinesList.ContainerFromIndex(0) is { } container
                && container.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("cart-line")) is { } row)
            {
                FlashRow(row, repeat: false); // 2026-11-06 (В7): общая подсветка (токен), вместе с подсветкой по LastAddedItemId
            }
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    // Cashiers often click away (e.g. straight to "Оплатить") instead of pressing Enter
    // after typing a quantity — commit on blur too, not just on the Enter key binding.
    private void QuantityInput_LostFocus(object? sender, RoutedEventArgs e)
    {
        // 2026-12-13 (аудит 13.12, А-7): строку меню пересобрала фоновая правка чека — старое поле исчезает и «теряет фокус». Это не уход кассира: недонабранное число не применяем,
        // меню откроется заново на новой строке (ReopenLineMenu), набранный текст лежит в самой строке (BasketPanelViewModel.CarryTypedQuantity).
        if (sender is TextBox { DataContext: CartLineItemVm stale } staleBox && IsMenuLineReplaced(stale))
        {
            NoteMenuLineReplaced(stale.ItemId, staleBox, hadFocus: true);
            return;
        }
        if (sender is TextBox { DataContext: CartLineItemVm line } && line.SetQuantityCommand?.CanExecute(line) == true)
            line.SetQuantityCommand.Execute(line);
    }

    // ── 2026-12-12 (Sunmi T2 Mini, «Слабое устройство»): облегчённая строка чека ──
    // Обычный шаблон строки (~70 элементов) остаётся в списке для обычного режима; в режиме UserPreferences.LowPerformanceMode список берёт LiteCartLine (BasketPanelView.axaml)
    // и меняет шаблон на лету вместе с режимом. Редкие действия и количество — в меню по нажатию на строку (CartLineMenu), удаление — той же кнопкой с тем же двойным нажатием.

    private Avalonia.Controls.Templates.IDataTemplate? _fullLineTemplate;
    private bool _liteLines;
    private Flyout? _lineMenu;
    private ContentControl? _lineMenuHost;

    /// <summary>Сейчас в списке чека облегчённая строка (тесты, диагностика).</summary>
    public bool UsesLiteLines => _liteLines;

    /// <summary>Содержимое открытого меню строки (null — меню закрыто); для тестов.</summary>
    public ContentControl? LineMenuContent => _lineMenuHost;

    private void OnLowPerformanceModeChanged() => Dispatcher.UIThread.Post(ApplyLineTemplate);

    private void ApplyLineTemplate()
    {
        var lite = UserPreferences.Instance.LowPerformanceMode;
        if (lite == _liteLines && CartLinesList.ItemTemplate is not null)
            return;
        HideLineMenu();
        if (lite && Resources.TryGetResource("LiteCartLine", null, out var template) && template is Avalonia.Controls.Templates.IDataTemplate liteTemplate)
        {
            CartLinesList.ItemTemplate = liteTemplate;
            _liteLines = true;
        }
        else
        {
            CartLinesList.ItemTemplate = _fullLineTemplate;
            _liteLines = false;
        }
    }

    private void LiteLine_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Border { DataContext: CartLineItemVm line } row)
            return;
        // Нажатие на кнопку внутри строки (корзина) — своё действие, меню не открываем.
        if (e.Source is Visual source && source.GetSelfAndVisualAncestors().TakeWhile(v => !ReferenceEquals(v, row)).OfType<Button>().Any())
            return;
        ShowLineMenu(row, line);
    }

    private void ShowLineMenu(Border row, CartLineItemVm line)
    {
        HideLineMenu();
        if (!Resources.TryGetResource("CartLineMenu", null, out var template) || template is not Avalonia.Controls.Templates.IDataTemplate menuTemplate)
            return;
        var host = new ContentControl { Content = line, ContentTemplate = menuTemplate };
        var flyout = new Flyout { Content = host, Placement = PlacementMode.BottomEdgeAlignedRight, ShowMode = FlyoutShowMode.Standard };
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_lineMenu, flyout))
            {
                _lineMenu = null;
                _lineMenuHost = null;
            }
        };
        _lineMenu = flyout;
        _lineMenuHost = host;
        flyout.ShowAt(row);
    }

    private void HideLineMenu()
    {
        var menu = _lineMenu;
        _lineMenu = null;
        _lineMenuHost = null;
        menu?.Hide();
    }

    /// <summary>Чек пересобрался (после «+»/«−» и любой правки строки модель создаёт новые объекты строк с тем же ItemId): если строки больше нет — меню закрываем, а если её заменили новым объектом —
    /// меню переоткроется на новой строке (2026-12-13, А-7: прежнее «переключить Content» не спасало — строка-якорь заменяется, и окно меню закрывалось само вместе с набором).</summary>
    private void SyncLineMenu()
    {
        if (_lineMenuHost?.Content is not CartLineItemVm shown)
            return;
        var fresh = _lines?.FirstOrDefault(l => ReferenceEquals(l, shown) || (shown.ItemId.Length > 0 && l.ItemId == shown.ItemId));
        if (fresh is null)
            HideLineMenu();
        else if (!ReferenceEquals(fresh, shown))
        {
            var box = _lineMenuHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
            NoteMenuLineReplaced(shown.ItemId, box, box?.IsFocused == true);
        }
    }

    // 2026-12-13 (аудит 13.12, А-7): меню строки живёт у строки списка. Фоновая правка цен (акции, оптовые ступени, ответ сервера) заменяет объект строки: список пересоздаёт строку-якорь,
    // окно меню закрывалось, а поле количества теряло фокус — и уход фокуса применял недонабранное число («1» вместо «12»). Теперь: уход фокуса из заменённой строки количество не применяет,
    // меню открывается заново у новой строки, фокус и курсор возвращаются, набранный текст берётся из строки (CarryTypedQuantity в модели).
    private sealed record MenuReopen(string ItemId, bool HadFocus, int Caret, int SelStart, int SelEnd);

    private MenuReopen? _menuReopen;
    private bool _lineMenuSwapping;

    private bool IsMenuLineReplaced(CartLineItemVm line) =>
        _lines is not null
        && !_lines.Contains(line)
        && (_lineMenuSwapping || _menuReopen is not null || ReferenceEquals(_lineMenuHost?.Content, line));

    private void NoteMenuLineReplaced(string itemId, TextBox? box, bool hadFocus)
    {
        if (_lineMenuSwapping || _menuReopen is not null || itemId.Length == 0)
            return;
        _menuReopen = new MenuReopen(itemId, hadFocus, box?.CaretIndex ?? 0, box?.SelectionStart ?? 0, box?.SelectionEnd ?? 0);
        Dispatcher.UIThread.Post(ReopenLineMenu, DispatcherPriority.Background);
    }

    private void ReopenLineMenu()
    {
        var resume = _menuReopen;
        _menuReopen = null;
        if (resume is null)
            return;
        var fresh = _lines?.FirstOrDefault(l => l.ItemId == resume.ItemId);
        if (fresh is null)
        {
            HideLineMenu();
            return;
        }
        var row = (CartLinesList.ContainerFromItem(fresh) as Control)?.GetVisualDescendants().OfType<Border>().FirstOrDefault(x => x.Classes.Contains("cart-line"));
        if (row is null)
        {
            // Строка вне видимой части списка — меню не к чему привязать: как раньше, применяем набранное и закрываем.
            HideLineMenu();
            if (fresh.SetQuantityCommand?.CanExecute(fresh) == true)
                fresh.SetQuantityCommand.Execute(fresh);
            return;
        }
        _lineMenuSwapping = true;
        try
        {
            ShowLineMenu(row, fresh);
        }
        finally
        {
            _lineMenuSwapping = false;
        }
        if (!resume.HadFocus)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_lineMenuHost is not { } host || !ReferenceEquals(host.Content, fresh))
                return;
            var box = host.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
            if (box is null)
                return;
            box.Focus();
            var length = box.Text?.Length ?? 0;
            box.SelectionStart = Math.Min(resume.SelStart, length);
            box.SelectionEnd = Math.Min(resume.SelEnd, length);
            box.CaretIndex = Math.Min(resume.Caret, length);
        }, DispatcherPriority.Input);
    }

    /// <summary>Кнопка действия в меню строки (скидка, весы, опт, торг, размер): команда строки выполняется как обычно, меню закрывается после неё.</summary>
    private void LineMenuAction_Click(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(HideLineMenu, DispatcherPriority.Background);

    /// <summary>2026-11-05 (аудит №4, Д4-04): удаление строки — двойное нажатие. Первое нажатие делает кнопку красной «Удалить?»
    /// на 3 секунды, второе — удаляет (прежнее поведение: коды доступа, причина, журнал — в RemoveCommand). Промах по «+» больше не убирает товар.</summary>
    // 2026-11-05 (ревью волн 0–3, п. 18): «взвод» держим по строке чека (ссылка + время), а не по классу кнопки: при прокрутке кнопку переиспользует другая строка, и одно нажатие
    // удалило бы чужой товар. По таймеру/при нажатии на другой строке возвращаем прежнюю надпись.
    private CartLineItemVm? _armedLine;
    private DateTime _armedUtc;
    private int _armSerial; // 2026-11-29: номер взвода — таймер снимает только свой взвод
    private Button? _armedButton;
    private TextBlock? _armedLabel;
    private string? _armedOriginalText;

    private void DisarmDelete()
    {
        if (_armedButton is not null)
        {
            _armedButton.Classes.Remove("armed");
            // 2026-11-06 (В7, ДС-2): имя вернулось с «Подтвердить удаление: …» на «Удалить из чека: …» (SetCurrentValue — привязка имени сохраняется).
            if (_armedLine is not null)
                _armedButton.SetCurrentValue(Avalonia.Automation.AutomationProperties.NameProperty, _armedLine.RemoveName);
        }
        if (_armedLabel is not null && _armedOriginalText is not null)
            _armedLabel.Text = _armedOriginalText;
        _armedLine = null;
        _armedButton = null;
        _armedLabel = null;
        _armedOriginalText = null;
    }

    private void CartDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CartLineItemVm line } btn)
            return;
        // 2026-11-29 (жалоба «товар долго лежит в корзине — трудно удалить»): «взвод» помним по ItemId строки, а не по ссылке: если чек пересобрался между двумя нажатиями
        // (ответ сервера по акциям, лимит остатка, скан), у строки новый объект — прежде второе нажатие снова только «взводило» кнопку и удалить не выходило.
        if (!NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts.LayoutCartDelete.IsConfirmed(_armedLine, _armedUtc, line, DateTime.UtcNow))
        {
            DisarmDelete();
            if (btn.Content is StackPanel { Children.Count: > 1 } panel && panel.Children[1] is TextBlock ask)
            {
                _armedLabel = ask;
                _armedOriginalText = ask.Text;
                ask.Text = Tr.T("Удалить?", "Өчүрөбү?", "Delete?", "Silinsin mi?", "O'chirilsinmi?");
            }
            btn.Classes.Add("armed");
            btn.SetCurrentValue(Avalonia.Automation.AutomationProperties.NameProperty, line.RemoveConfirmName); // 2026-11-06 (В7, ДС-2): у «Удалить?» есть имя для диктора и UIA
            _armedLine = line;
            _armedUtc = DateTime.UtcNow;
            var armSerial = ++_armSerial;
            _armedButton = btn;
            // 2026-11-29: таймер снимает только СВОЙ взвод (прежний таймер той же строки не должен снять новый взвод раньше 3 с).
            Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (_armSerial == armSerial)
                    DisarmDelete();
            }, TimeSpan.FromSeconds(3));
            return;
        }
        DisarmDelete();
        if (line.RemoveCommand?.CanExecute(line) == true)
            line.RemoveCommand.Execute(line);
        else
            LayoutCartDelete.NotifyRemoveBusy(line); // 2026-11-29: раньше — молчание; теперь «подождите» кассиру и строка [CART] в журнал
    }

    /// <summary>«Списание» в меню «Ещё» (2026-09-27). Логика — в <see cref="BasketExtraActions"/>
    /// (2026-09-28): то же меню есть у других раскладок кассы.</summary>
    private async void WriteOff_Click(object? sender, RoutedEventArgs e) =>
        await BasketExtraActions.WriteOffAsync(this, DataContext as BasketPanelViewModel).ConfigureAwait(true);

    private void Rental_Click(object? sender, RoutedEventArgs e) =>
        BasketExtraActions.Rental(DataContext as BasketPanelViewModel);

    /// <summary>2026-11-12 (КТ2): «Списки к школе» (сфера «Канцтовары»).</summary>
    private void SchoolLists_Click(object? sender, RoutedEventArgs e) =>
        _ = NurMarketKassa.AvaloniaHost.Views.Dialogs.SchoolListLauncher.OpenAsync(this, DataContext as BasketPanelViewModel);

    /// <summary>2026-11-12 (КТ3): «Счёт из этого чека» (сфера «Канцтовары»).</summary>
    private void InvoiceFromReceipt_Click(object? sender, RoutedEventArgs e) =>
        NurMarketKassa.AvaloniaHost.Views.InvoiceFromReceipt.Open(this, DataContext as BasketPanelViewModel);

    /// <summary>2026-11-13 (Н-2): «Клавиши: ?» в пустом чеке — шпаргалка клавиш (то же окно, что по «?» и F1).</summary>
    private void EmptyCartKeysLink_Click(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as NurMarketKassa.AvaloniaHost.Views.MainKassir.MainWindow)?.OpenHotkeysCheatSheet();

    /// <summary>«Печать последнего чека» в меню «Ещё» (2026-09-27), см. <see cref="BasketExtraActions"/>.</summary>
    private async void PrintLastReceipt_Click(object? sender, RoutedEventArgs e) =>
        await BasketExtraActions.PrintLastReceiptAsync(sender as Button, DataContext as BasketPanelViewModel).ConfigureAwait(true);

    /// <summary>2026-10-04, Android: камера как сканер — код уходит в чек как скан USB-сканера.</summary>
    private async void CameraScanButton_Click(object? sender, RoutedEventArgs e) =>
        await NurMarketKassa.AvaloniaHost.Controls.CameraScanButton.ClickAsScanAsync((Avalonia.Controls.Control)sender!).ConfigureAwait(true);
}
