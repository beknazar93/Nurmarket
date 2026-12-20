// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — горячие клавиши, сканер штрихкодов, ввод количества сканером, всплывающие окна
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Converters;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using ApiThrottle = NurMarketKassa.Services.Api.ApiThrottle; // 2026-10-30: «Сервер занят» (429), общий щит запросов
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels.Main;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

public partial class MainWindow
{
    private void OpenHotkeySettings_Click(object? sender, RoutedEventArgs e) => NavigateSettingsHotkeys();

    /// <summary>2026-12-04 (настройки, этап 1, В1): «Горячие» в шапке и пункт ☰ открывают Настройки → «Клавиши» (одна страница вместо отдельного окна).
    /// 2026-10-27, аудит С-17: клавиши меняют кнопки для всей кассы (можно снять «Оплату» с Enter) — как и остальные Настройки, только с правом «Настройки».</summary>
    internal void NavigateSettingsHotkeys()
    {
        if (!Authorize(PosPermissions.ViewSettings))
            return;
        _viewModel.CloseSideMenu();
        // уже открытые Настройки не дублируются — выходят вперёд и переходят на «Клавиши»
        NurMarketKassa.AvaloniaHost.Views.Dialogs.WindowSingleton.ShowOnce(this, () =>
        {
            var settings = App.GetRequiredService<PosSettingsWindow>();
            settings.Closed += (_, _) => RestoreScannerFocus(); // как после прежнего окна «Горячие клавиши»
            return settings;
        }).SelectNavTab("keys");
    }

    private void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // Действия на одиночных клавишах разбирает OnPlainHotkeyTunnel (со своими правилами
        // фокуса и сканера), здесь — только комбинации с Ctrl/Alt: они работают из любого поля.
        if (_hotkeys.TryMatch(e, plain: false, out var action))
        {
            e.Handled = true;
            ExecuteHotkey(action);
            return;
        }

        // 2026-12-04: «Простая касса» — свои клавиши крупных кнопок (F2, F3…); группа быстрых товаров на той же клавише важнее.
        if (SimpleView is { } simple && !_viewModel.IsSideMenuOpen && simple.TryHandleKey(e, FocusManager?.GetFocusedElement() is TextBox))
        {
            e.Handled = true;
            return;
        }

        // 2026-10-28: F5 — «Обновить» (как кнопка ⟳ во всех видах кассы). Если на F5 назначена группа быстрых товаров — она важнее.
        if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None && !_viewModel.Catalog.HasProductsInHotkeyGroup("F5"))
        {
            e.Handled = true;
            if (_viewModel.RefreshAllCommand.CanExecute(null))
                _viewModel.RefreshAllCommand.Execute(null);
            return;
        }

        // 2026-11-13 (Н-2): F1 — шпаргалка клавиш, если на F1 не назначена группа быстрых товаров (иначе группа важнее, как у F5).
        if (e.Key == Key.F1 && TryOpenCheatSheetByKey(e))
            return;

        if (e.KeyModifiers == KeyModifiers.None && TryGetHotkeyGroup(e.Key, out var group))
        {
            e.Handled = true;
            OpenHotkeyGroup(group);
            return;
        }

        // Esc на кассе (2026-09-24): закрывает боковое меню, а из поля поиска или ввода кода
        // возвращает к сканеру (поиск при этом очищается). Чек Esc не трогает.
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (_viewModel.IsSideMenuOpen)
            {
                _viewModel.CloseSideMenu();
                return;
            }

            // 2026-12-04: в «Простой кассе» Esc сначала закрывает страницу кнопок и возвращает чек.
            if (SimpleView?.ClosePage() == true)
            {
                RestoreScannerFocus();
                return;
            }

            if (FocusManager?.GetFocusedElement() is TextBox { Name: "ProductSearchBox" } search)
                search.Text = "";
            _viewModel.Basket.ResetPendingQuantity(); // 2026-11-13 (Н-2): Esc сбрасывает набранное «3*»
            RestoreScannerFocus();
            return;
        }

        if (FocusManager?.GetFocusedElement() is TextBox)
            return;
        if (ReferenceEquals(e, _scanKeySeenInTunnel))
            return;

        // 2026-11-13 (Н-2): вне полей ввода — «?» открывает шпаргалку клавиш; «3», «*» — количество для следующего скана (цифры по-прежнему идут и сканеру).
        if (TryOpenCheatSheetByKey(e) || TrackTypedQuantity(e))
            return;

        _barcodeInputService.ProcessKeyDown(e);
    }

    /// <summary>Действия на одиночных клавишах без Ctrl/Alt (Настройки → Клавиши): «Оплата»
    /// (по умолчанию Enter — просьба пользователя 2026-09-16), «Добавить товар в чек» (Num +) и
    /// «Убавить / убрать товар» (Num −) — 2026-09-27. Вынесено в Tunnel, чтобы гарантированно
    /// сработать раньше локальных Bubble-обработчиков внутри окна (см. комментарий у регистрации).
    /// Не перехватывает, когда фокус в текстовом поле — там клавиша нужна для набора.</summary>
    private void OnPlainHotkeyTunnel(object? sender, KeyEventArgs e)
    {
        // 2026-10-20: открыто меню ☰ «Новое» — Enter/Num± разбирает меню (пункт, поиск, сканер), не «Оплата» и не чек.
        if (NurMarketKassa.AvaloniaHost.Views.Main.Controls.SideMenuView.CapturesKeyboard)
            return;
        // 2026-11-29 (жалоба «товар долго лежит в корзине — трудно удалить»): клавиша Delete убирает ВЫДЕЛЕННУЮ строку чека (подтверждение — повторным нажатием).
        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && TryDeleteSelectedLine())
        {
            e.Handled = true;
            return;
        }
        if (!_hotkeys.TryMatch(e, plain: true, out var action))
            return;
        if (FocusManager?.GetFocusedElement() is TextBox focusedBox)
        {
            // 2026-10-27, аудит С-16: в виде «1С» фокус всегда в поле сканера — Enter («Оплата»), Num+ и Num− не работали.
            // Пока поле пустое, это не набор, а покой: клавиши идут к действиям. Enter сразу за сканом (второй Enter
            // сканера, CR+LF, поле уже очищено) съедаем — он не «Оплата».
            if (focusedBox is not { Name: "ScannerBox" })
                return;
            if (!string.IsNullOrEmpty(focusedBox.Text))
            {
                if (e.Key == Key.Enter)
                    _oneCScanEnterTick = Environment.TickCount64;
                return;
            }
            if (e.Key == Key.Enter && Environment.TickCount64 - _oneCScanEnterTick is >= 0 and < 400)
            {
                e.Handled = true;
                return;
            }
        }

        switch (action)
        {
            case PosHotkeyAction.Pay:
                TryPayFromKeyboard(e);
                return;
            case PosHotkeyAction.AddCatalogItem:
                // Num + / Num − сканер не печатает (он шлёт клавиши основной клавиатуры), но
                // забираем их раньше буфера сканера, иначе Num − ушёл бы туда как «-».
                e.Handled = true;
                AddFromCatalogOrIncrease();
                return;
            case PosHotkeyAction.DecreaseQuantity:
                e.Handled = true;
                DecreaseOrRemoveLine();
                return;
            default:
                if (_barcodeInputService.HasBufferedInput)
                    return;
                e.Handled = true;
                ExecuteHotkey(action);
                return;
        }
    }

    private long _oneCScanEnterTick;

    private void TryPayFromKeyboard(KeyEventArgs e)
    {
        // 2026-09-16, срочный живой баг ("при сканировании сразу идёт на оплатить"): сканер
        // штрихкода эмулирует быстрый набор с клавиатуры и завершает каждый скан символом
        // Enter — если в корзине уже есть хотя бы один товар (после первого скана), этот Enter
        // раньше перехватывался здесь и нажимал "Оплатить" вместо завершения добавления
        // следующего отсканированного товара. HasBufferedInput истинно, пока в буфере сканера
        // ещё копятся быстро введённые символы — значит текущий Enter завершает скан, а не
        // осознанное нажатие кассира, и его нужно пропустить сюда дальше, к самому сканеру.
        if (_barcodeInputService.HasBufferedInput)
            return;
        // 2026-10-20 (П1-0, живая проверка: окно оплаты большого чека открылось во время сканирования): Enter сразу
        // за сканом (второй Enter сканера, CR+LF) — часть скана, а не «Оплата»: его съедаем.
        if (_barcodeInputService is AvaloniaKeyboardWedgeBarcodeService { ScanJustCompleted: true })
        {
            e.Handled = true;
            return;
        }
        if (!_viewModel.Basket.HasItems || _viewModel.Basket.IsBusy)
            return;
        if (!_viewModel.Basket.PayCommand.CanExecute(null))
            return;

        e.Handled = true;
        _viewModel.Basket.PayCommand.Execute(null);
    }

    /// <summary>Пока фокус нигде в каталоге не стоял (стоит на тулбарном Button/окне — обычное
    /// состояние покоя для сканера штрихкодов), первая стрелка вместо встроенной директивной
    /// Tab-навигации Avalonia "входит" в каталог: ставит курсор на первый товар и передаёт
    /// фокус ListBox'у, дальше стрелками уже управляет сам ListBox/WrapPanel. Если фокус уже
    /// где-то внутри каталога (после клика по плитке реальный фокус часто оседает на кнопке
    /// самой плитки, а не на ListBox) — не перехватываем, иначе вторая и все следующие стрелки
    /// не доходили бы до штатной навигации ListBox'а.</summary>
    private void OnArrowKeyTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right))
            return;
        // 2026-10-20: при открытом меню ☰ «Новое» стрелки выбирают его пункты, а не товар в каталоге под затемнением.
        if (NurMarketKassa.AvaloniaHost.Views.Main.Controls.SideMenuView.CapturesKeyboard)
            return;

        var focused = FocusManager?.GetFocusedElement() as Control;
        if (focused is TextBox || ActiveCatalogSurface?.ContainsFocus(focused) == true)
            return;

        // 2026-12-04: в «Простой кассе» стрелки вверх/вниз выбирают строку чека.
        if (e.Key is Key.Up or Key.Down && SimpleView?.MoveSelection(e.Key == Key.Up ? -1 : 1) == true)
        {
            e.Handled = true;
            return;
        }

        if (ActiveCatalogSurface?.TryEnterCatalogNavigation() == true)
            e.Handled = true;
    }

    /// <summary>Каталог, которым сейчас управляет клавиатура (2026-09-28, раскладки кассы):
    /// в «Классике» — CatalogPanel, как было; в «Табличной», «Карточках», «Минимале», «Профи» —
    /// сама раскладка; в «1С» плиток нет — null, и клавиши ведут себя как раньше при скрытом каталоге.</summary>
    private ICatalogKeyboardSurface? ActiveCatalogSurface =>
        MainContentGrid.IsVisible ? CatalogPanel
        : AltLayoutHost.IsVisible ? _altLayout as ICatalogKeyboardSurface
        : null;

    /// <summary>F1-F12 без модификаторов — группы быстрых товаров (как в веб-версии NurCRM),
    /// не конфликтуют с действиями кассы: те переведены на Ctrl+... в PosHotkeyService.</summary>
    /// <summary>Товары горячей клавиши — отдельным окном, а не фильтром каталога.
    ///
    /// Фильтр менял список слева и держался, пока его не снимут тем же нажатием: продавец
    /// терял из виду остальной каталог и не всегда понимал, почему товаров стало мало. Окно
    /// живёт ровно один выбор: нажал товар — он в чеке, окно закрылось, каталог не тронут.</summary>
    internal void OpenHotkeyGroup(string group)
    {
        // Цикл (2026-09-28): другая F-клавиша при открытом окне закрывает его и открывает
        // свою группу сразу — раньше окно не менялось, его надо было закрыть и нажать снова.
        string? next = group;
        for (var guard = 0; next != null && guard < 50; guard++)
        {
            var current = next;
            var products = LocalProductRepository.Instance.LoadAllTiles()
                // Именно HotkeyGroup: в модели есть ещё похожее HotkeyGroupName, но из базы
                // заполняется это поле — по второму список всегда выходил пустым.
                .Where(p => string.Equals(p.HotkeyGroup, current, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var chosen = HotkeyGroupDialog.Show(this, current, products, out next);
            if (chosen != null)
            {
                _viewModel.Catalog.SelectProductCommand.Execute(chosen);
                return;
            }
        }
    }

    private static bool TryGetHotkeyGroup(Key key, out string group)
    {
        if (key is >= Key.F1 and <= Key.F12)
        {
            group = "F" + (key - Key.F1 + 1);
            return true;
        }

        group = "";
        return false;
    }

    private void ExecuteHotkey(PosHotkeyAction action)
    {
        switch (action)
        {
            case PosHotkeyAction.Checkout:
                ExecuteCommand(_viewModel.Basket.PayCommand);
                break;
            case PosHotkeyAction.ClearCart:
                ExecuteCommand(_viewModel.Basket.ClearCartCommand);
                break;
            case PosHotkeyAction.ToggleCustomerDisplay:
                ToggleCustomerDisplay();
                break;
            case PosHotkeyAction.ApplyDiscount:
                ExecuteCommand(_viewModel.Basket.ApplyOrderDiscountCommand);
                break;
            case PosHotkeyAction.FocusProductSearch:
                if (SimpleView is { } simple)
                    simple.OpenSearch(); // 2026-12-04: в «Простой кассе» поиск — на странице быстрых товаров
                else
                    ActiveCatalogSurface?.FocusProductSearch();
                break;
            case PosHotkeyAction.Pay:
                ExecuteCommand(_viewModel.Basket.PayCommand);
                break;
            case PosHotkeyAction.AddCatalogItem:
                AddFromCatalogOrIncrease();
                break;
            case PosHotkeyAction.DecreaseQuantity:
                DecreaseOrRemoveLine();
                break;
        }
    }

    /// <summary>«Добавить товар в чек»: товар под рамкой каталога (её двигают стрелками), а если
    /// рамки нет — ещё одна единица последней строки чека (строки идут новыми сверху).</summary>
    private void AddFromCatalogOrIncrease()
    {
        if (ActiveCatalogSurface?.TryAddHighlightedProduct() == true)
            return;

        var basket = _viewModel.Basket;
        var line = SimpleView?.SelectedLine ?? basket.Lines.FirstOrDefault(); // 2026-12-04: в «Простой кассе» строка чека выделена всегда
        if (line is null)
        {
            basket.CartMessage = Tr.T("Выберите товар стрелками в каталоге или отсканируйте штрихкод.",
                "Каталогдон товарды жебелер менен тандаңыз же штрихкодду сканерлеңиз.",
                "Pick a product in the catalog with the arrow keys or scan a barcode.",
                "Katalogda ok tuşlarıyla bir ürün seçin veya barkodu okutun.",
                "Katalogdan mahsulotni strelkalar bilan tanlang yoki shtrix-kodni skanerlang.");
            return;
        }

        if (basket.IncreaseQuantityCommand.CanExecute(line))
            basket.IncreaseQuantityCommand.Execute(line);
    }

    /// <summary>«Убавить / убрать товар»: строка товара под рамкой каталога (самая новая, если
    /// строк у товара несколько), а без рамки — последняя строка чека. Больше одной штуки —
    /// минус одна, одна — строка убирается той же командой, что корзина у строки: с проверкой
    /// права на удаление и кода сотрудника.</summary>
    private void DecreaseOrRemoveLine()
    {
        var basket = _viewModel.Basket;
        var product = ActiveCatalogSurface?.HighlightedProduct;
        // 2026-11-29 (жалоба «товар долго лежит в корзине — трудно удалить»): без рамки каталога — выделенная в чеке строка (если она есть), иначе, как раньше, самая новая.
        var line = product is null
            ? SelectedCartLine() ?? basket.Lines.FirstOrDefault()
            : basket.Lines.FirstOrDefault(l => string.Equals(l.ProductId, product.Id, StringComparison.OrdinalIgnoreCase));
        if (line is null)
        {
            if (product is not null)
                basket.CartMessage = Tr.T($"«{product.Title}» нет в чеке.", $"«{product.Title}» чекте жок.",
                    $"“{product.Title}” is not in the receipt.", $"«{product.Title}» fişte yok.", $"«{product.Title}» chekda yo'q.");
            return;
        }

        if (basket.DecreaseQuantityCommand.CanExecute(line))
            basket.DecreaseQuantityCommand.Execute(line);
        else if (basket.RemoveLineCommand.CanExecute(line))
            basket.RemoveLineCommand.Execute(line);
    }

    /// <summary>2026-11-29: выделенная в чеке строка активной раскладки («Классика» — список чека, «1С» — список позиций; в остальных видах выделения нет — null).
    /// Строка должна быть ещё в чеке (после пересборки чека выделение слетает само).</summary>
    internal CartLineItemVm? SelectedCartLine()
    {
        CartLineItemVm? selected = null;
        if (MainContentGrid.IsVisible)
            selected = CartPanelView.GetVisualDescendants().OfType<BasketPanelView>().FirstOrDefault()?.SelectedLine;
        else if (AltLayoutHost.IsVisible && _altLayout is OneCLayoutView oneC)
            selected = oneC.SelectedLine;
        else if (SimpleView is { } simple)
            selected = simple.SelectedLine; // 2026-12-04
        return selected is not null && _viewModel.Basket.Lines.Contains(selected) ? selected : null;
    }

    private string? _deleteArmedItemId;
    private DateTime _deleteArmedUtc;

    /// <summary>2026-11-29: Delete по выделенной строке чека. Осторожность такая же, как у кнопки «корзина» (двойное нажатие): первое нажатие — подсказка в строке под чеком,
    /// второе в течение 3 секунд — удаление той же командой, что у кнопки (право на удаление, причина, код сотрудника/PIN — как всегда). Не срабатывает, пока фокус в текстовом поле.</summary>
    private bool TryDeleteSelectedLine()
    {
        if (FocusManager?.GetFocusedElement() is TextBox focusedBox && focusedBox is not { Name: "ScannerBox", Text: null or "" })
            return false;
        var line = SelectedCartLine();
        if (line is null || string.IsNullOrEmpty(line.ItemId))
            return false;
        var basket = _viewModel.Basket;
        if (_deleteArmedItemId == line.ItemId && DateTime.UtcNow - _deleteArmedUtc < TimeSpan.FromSeconds(3))
        {
            _deleteArmedItemId = null;
            if (basket.RemoveLineCommand.CanExecute(line))
                basket.RemoveLineCommand.Execute(line);
            else
                line.RemoveBusyNotice?.Invoke();
            return true;
        }
        _deleteArmedItemId = line.ItemId;
        _deleteArmedUtc = DateTime.UtcNow;
        basket.CartMessage = Tr.T($"Убрать «{line.Title}» из чека? Нажмите Delete ещё раз.", $"«{line.Title}» чектен өчүрүлсүнбү? Delete баскычын дагы бир жолу басыңыз.",
            $"Remove “{line.Title}” from the receipt? Press Delete again.", $"«{line.Title}» fişten silinsin mi? Delete tuşuna bir kez daha basın.",
            $"«{line.Title}» chekdan o'chirilsinmi? Delete tugmasini yana bir marta bosing.");
        return true;
    }

    private void ToggleCustomerDisplay()
    {
        if (_customerDisplay.IsOpen)
        {
            _ = _customerDisplay.CloseAsync(true, "Ctrl+M или кнопка «Экран покупателя» в кассе"); // 2026-11-11 (Д-6): путь — в журнал
            // 2026-10-21 (пакет 6, п. 56): без модального окна — строкой под чеком.
            _viewModel.Basket.CartMessage = Tr.T("Экран покупателя скрыт.", "Сатып алуучунун экраны жашырылды.", "Customer display hidden.", "Müşteri ekranı gizlendi.", "Xaridor ekrani yashirildi.");
            RestoreScannerFocus();
            return;
        }

        if (!CustomerDisplayGate.Available)
            return; // 2026-12-11: не куплен «Касса Плюс» — Ctrl+M ничего не делает
        var result = _customerDisplay.TestSecondaryScreen(this);
        // 2026-10-21 (пакет 6, п. 56): успех — строкой под чеком, без модального окна.
        if (result.IsSuccess)
            _viewModel.Basket.CartMessage = result.Message;
        else
            _prompts.ShowWarning(result.Message);
        RestoreScannerFocus();
    }

    private static void ExecuteCommand(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
            command.Execute(null);
    }

    private void OnGlobalPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 2026-10-27, аудит В-8: касание/клик — не скан; недобранные символы быстрого набора забываем, чтобы Enter
        // для «Оплаты» после клика не ушёл как конец старого скана.
        (_barcodeInputService as AvaloniaKeyboardWedgeBarcodeService)?.DiscardBuffer();
        // Never move focus while an interactive control is processing a press.
        // Doing it between PointerPressed and PointerReleased cancels Click on
        // touchscreens and on some mouse drivers.
        if (IsInteractivePointerTarget(e.Source))
            return;

        Dispatcher.UIThread.Post(RestoreScannerFocus, DispatcherPriority.Background);
    }

    private static bool IsInteractivePointerTarget(object? source)
    {
        for (var control = source as Control; control is not null; control = control.Parent as Control)
        {
            if (control is Button or TextBox or ComboBox or ListBox or DataGrid or
                Slider or ScrollBar or ScrollViewer or GridSplitter or NumericUpDown or
                DatePicker or Calendar or MenuItem or TabItem or ToggleSwitch or
                CheckBox or RadioButton)
                return true;
        }
        return false;
    }

    private void RestoreScannerFocus()
    {
        // 2026-10-20, живая проверка («после „Фильтр“ сканер ломается до конца сеанса»): окно было
        // нефокусируемым, Focus() молча не срабатывал, а ClearFocus() в Avalonia 11 возвращает фокус на
        // элемент, запомненный окном (нажатую кнопку), — и при каждой активации после модального окна
        // окно снова ставило фокус на «Фильтр». Теперь окно фокусируемое (Focusable в MainWindow.axaml),
        // Focus() запоминает само окно. Пока активно другое окно кассы (диалог), фокус у него не отнимаем:
        // FocusManager в Avalonia один на всё приложение.
        if (!IsActive && IsAnotherAppWindowActive())
            return;
        if (!Focus())
        {
            FocusManager?.ClearFocus();
            Focus();
        }
    }

    private bool IsAnotherAppWindowActive() =>
        Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
        && desktop.Windows.Any(w => !ReferenceEquals(w, this) && w.IsActive);

    /// <summary>2026-10-20, живая проверка: Enter, которым сканер заканчивает код, раньше доходил до
    /// элемента с фокусом (кнопка, плитка, вкладка) и нажимал его — товар не добавлялся. Если в буфере
    /// сканера уже готовый код, Enter забирает сканер раньше всех (Tunnel). Обычный Enter кассира
    /// (буфер пуст или набран медленно) идёт дальше как раньше — «Оплата» и т.д. В текстовом поле — не трогаем.</summary>
    private void OnScanEnterTunnel(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        var focused = FocusManager?.GetFocusedElement();
        // 2026-10-20 (живой аудит кассы, К4): курсор в поиске каталога — скан раньше уходил туда текстом, Enter ничего не
        // добавлял. Клавиши поиска передаём и сканеру (символы остаются в поле — ручной набор как раньше); код,
        // набранный со скоростью сканера и законченный Enter, уходит в чек, поиск очищается.
        if (focused is TextBox { Name: "ProductSearchBox" } productSearch)
        {
            FeedScannerFromProductSearch(productSearch, e);
            return;
        }
        // 2026-11-01 (аудит 10 из 10, К-07): курсор в поле количества (строка чека или «Кол-во» панели чека) — скан раньше ложился туда цифрами
        // и обрезался до 5 знаков (количество 48 700, Enter применял его). Теперь код, набранный со скоростью сканера и законченный Enter,
        // уходит в чек как обычный скан, а в поле возвращается прежнее количество.
        if (focused is TextBox qtyBox && IsQuantityBox(qtyBox))
        {
            // Живая регрессия Р-4: если быстрая серия не распозналась (синтетический ввод, медленный сканер), цифры штрихкода копим сами —
            // поле количества обрезает их до 5 знаков, а Enter с 8+ цифрами подряд это всегда штрихкод, не количество.
            TrackQuantityDigits(qtyBox, e);
            FeedScannerFromProductSearch(qtyBox, e, quantityBox: true);
            if (e.Key == Key.Enter)
            {
                if (!e.Handled)
                    TryScanFromQuantityDigits(qtyBox, e);
                _qtyScanDigits = "";
            }
            return;
        }
        if (focused is TextBox)
            return;

        // 2026-10-20, живая проверка («Табличная»: открыто меню «Ещё» → скан → открылись «Отложенные корзины»):
        // в открытом всплывающем меню цифры сканера забирало меню, а Enter нажимал пункт меню. Пока фокус во
        // всплывающем окне кассы (меню, выпадашка), клавиши сначала идут сканеру; готовый код закрывает меню и
        // уходит в чек, как обычный скан. Обычные стрелки/Enter/Esc кассира меню получает как раньше.
        // 2026-10-21: на Android свой TopLevel (Shell\TopLevel.cs) и меню без PopupRoot — блок не собирался (CS8121).
#if !NURANDROID
        if (focused is Visual visual && TopLevel.GetTopLevel(visual) is PopupRoot popupRoot && ReferenceEquals(popupRoot.ParentTopLevel, this))
        {
            OnPopupScanKey(popupRoot, e);
            return;
        }
#endif

        if (e.Key == Key.Enter && _barcodeInputService is AvaloniaKeyboardWedgeBarcodeService { HasCompleteScan: true })
            _barcodeInputService.ProcessKeyDown(e);
    }

    private int _searchFastRun;
    private TextBox? _qtyScanBox;
    private long _qtyScanLastTick;
    private ulong? _qtyScanLastRaw;
    private bool _qtyTextGuard;
    private const int QuantityBarcodeMinDigits = 8;

    private void TrackQuantityDigits(TextBox box, KeyEventArgs e)
    {
        var digit = e.Key is >= Key.D0 and <= Key.D9 ? (char)('0' + (e.Key - Key.D0))
            : e.Key is >= Key.NumPad0 and <= Key.NumPad9 ? (char)('0' + (e.Key - Key.NumPad0))
            : '\0';
        if (digit == '\0')
        {
            // Приёмка Р-4: любая клавиша, кроме цифры (Enter и Shift не в счёт), — Backspace, Delete, стрелки, Esc — обнуляет счётчик: это правка, а не скан.
            if (e.Key is not (Key.Enter or Key.LeftShift or Key.RightShift))
                _qtyScanDigits = "";
            return;
        }
        // Пауза между цифрами — по времени нажатия (метка сообщения Windows), не обработки: чек в строке перерисовывается долго. Нет метки — по часам.
        var raw = AvaloniaKeyboardWedgeBarcodeService.KeyPressTimestamp();
        var now = Environment.TickCount64;
        var gap = raw is { } r && _qtyScanLastRaw is { } lr && r >= lr ? (long)(r - lr) : now - _qtyScanLastTick;
        // Цифры, набранные вручную (пауза больше 300 мс), штрихкодом не считаются: счёт начинается заново.
        if (!ReferenceEquals(box, _qtyScanBox) || _qtyScanDigits.Length == 0 || gap > 300 || gap < 0)
        {
            _qtyScanDigits = "";
            _qtyScanBefore = box.Text ?? "";
            _qtyScanBox = box;
        }
        _qtyScanDigits += digit;
        _qtyScanLastTick = now;
        _qtyScanLastRaw = raw;
    }

    /// <summary>Enter сразу за серией цифр (до 500 мс по времени нажатия) — иначе это ручной ввод, а не скан.</summary>
    private bool EnterFollowsDigits()
    {
        var raw = AvaloniaKeyboardWedgeBarcodeService.KeyPressTimestamp();
        return raw is { } r && _qtyScanLastRaw is { } lr && r >= lr
            ? r - lr <= 500
            : Environment.TickCount64 - _qtyScanLastTick <= 500;
    }

    /// <summary>Enter в поле количества, накоплено 8+ цифр подряд — это штрихкод: поле возвращает прежнее количество, товар добавляется как обычным сканом.</summary>
    private void TryScanFromQuantityDigits(TextBox box, KeyEventArgs e)
    {
        if (!ReferenceEquals(box, _qtyScanBox) || _qtyScanDigits.Length < QuantityBarcodeMinDigits || !EnterFollowsDigits()
            || _barcodeInputService is not AvaloniaKeyboardWedgeBarcodeService wedge)
            return;
        var code = _qtyScanDigits;
        e.Handled = true;
        box.Text = _qtyScanBefore;
        wedge.DiscardBuffer();
        _scanFromOwnPopup = true;
        try
        {
            wedge.Inject(code);
        }
        finally
        {
            _scanFromOwnPopup = false;
        }
        PosLogger.Log("Скан в поле количества: код ушёл в чек, количество не изменено.", "SCAN");
        RestoreScannerFocus();
    }

    /// <summary>Значение поля количества установлено целиком (вставка, ввод через автоматизацию, сканер-«клавиатура» без событий клавиш):
    /// 8+ цифр подряд — штрихкод; поле возвращает прежнее количество, товар добавляется как сканом.</summary>
    private void OnQuantityTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_qtyTextGuard || e.Source is not TextBox box || !IsQuantityBox(box))
            return;
        var text = box.Text ?? "";
        if (text.Length < QuantityBarcodeMinDigits || !text.All(char.IsDigit))
        {
            if (_qtyLastShortText.TryGetValue(box, out var prevShort) && text.Length < prevShort.Length)
                _qtyScanDigits = ""; // приёмка Р-4: стирание (Backspace/очистка) — не добавление цифры
            _qtyLastShortText.AddOrUpdate(box, text);
            return;
        }
        _qtyLastShortText.TryGetValue(box, out var previous);
        _qtyTextGuard = true;
        try
        {
            box.Text = string.IsNullOrEmpty(previous) ? "1" : previous;
        }
        finally
        {
            _qtyTextGuard = false;
        }
        if (_barcodeInputService is AvaloniaKeyboardWedgeBarcodeService wedge)
            Dispatcher.UIThread.Post(() =>
            {
                _scanFromOwnPopup = true;
                try
                {
                    wedge.Inject(text);
                }
                finally
                {
                    _scanFromOwnPopup = false;
                }
                PosLogger.Log("Скан в поле количества (значение целиком): код ушёл в чек, количество не изменено.", "SCAN");
                RestoreScannerFocus();
            });
    }

    /// <summary>2026-11-01 (К-07): поле количества — в строке чека (DataContext строки) или «Кол-во» панели чека (5 знаков, привязка к панели).</summary>
    private static bool IsQuantityBox(TextBox box) =>
        box.DataContext is CartLineItemVm || (box.DataContext is BasketPanelViewModel && box.MaxLength == 5);
    private long _lastSearchKeyTick;
    private ulong? _lastSearchKeyRaw;

    /// <summary>2026-10-20 (живой аудит кассы, К4): клавиши поля поиска каталога — и сканеру. Скан: ≥ 4 знака подряд быстрее
    /// 50 мс (по времени нажатия, как у сканера — AvaloniaKeyboardWedgeBarcodeService) и Enter сразу за ними (до 150 мс) —
    /// так человек не печатает (как в поиске меню ☰ «Новое»). Тогда код — в чек, поле поиска очищается, курсор — сканеру.
    /// Иначе Enter и символы — полю, как раньше (буфер сканера забывается).</summary>
    private void FeedScannerFromProductSearch(TextBox search, KeyEventArgs e, bool quantityBox = false)
    {
        if (_barcodeInputService is not AvaloniaKeyboardWedgeBarcodeService wedge)
            return;
        var now = Environment.TickCount64;
        if (e.Key == Key.Enter)
        {
            // 2026-11-01 (живая проверка Д-3): «свежесть» Enter — по времени нажатия клавиш (метка сообщения), а не обработки: в поле количества
            // строки каждая цифра перерисовывает чек, обработка шла дольше 150 мс, и скан не распознавался. Нет метки — по часам, как раньше.
            var enterRaw = AvaloniaKeyboardWedgeBarcodeService.KeyPressTimestamp();
            var fresh = enterRaw is { } er && _lastSearchKeyRaw is { } elr && er >= elr
                ? er - elr < 150
                : now - _lastSearchKeyTick is >= 0 and < 150;
            if (wedge.ScanJustCompleted)
            {
                e.Handled = true; // второй Enter сканера (CR+LF)
                return;
            }
            if (_searchFastRun >= 3 && fresh && wedge.HasCompleteScan)
            {
                _searchFastRun = 0;
                _scanFromOwnPopup = true; // окно кассы активно, но фокус в поле — код всё равно наш (см. OnBarcodeScanned)
                try
                {
                    wedge.ProcessKeyDown(e); // готовый код → BarcodeScanned → очередь сканов чека
                }
                finally
                {
                    _scanFromOwnPopup = false;
                }
                e.Handled = true;
                if (quantityBox)
                {
                    search.Text = _quantityBoxBeforeScan; // 2026-11-01 (К-07): прежнее количество, а не цифры штрихкода
                    PosLogger.Log("Скан в поле количества: код ушёл в чек, количество не изменено.", "SCAN");
                }
                else
                {
                    // 2026-12-03 («Запомнить последний поиск»): скан не становится запросом — в поле возвращается то, что было до него.
                    var remember = UserPreferences.Instance.RememberLastSearch;
                    search.Text = remember ? _searchBoxBeforeScan : "";
                    PosLogger.Log(remember
                        ? "Скан в поле поиска каталога: код ушёл в чек, прежний поиск оставлен."
                        : "Скан в поле поиска каталога: код ушёл в чек, поиск очищен.", "SCAN");
                }
                RestoreScannerFocus();
                return;
            }
            wedge.DiscardBuffer();
            _searchFastRun = 0;
            return;
        }

        var raw = AvaloniaKeyboardWedgeBarcodeService.KeyPressTimestamp();
        long delta = raw is { } r && _lastSearchKeyRaw is { } lr && r >= lr ? (long)Math.Min(r - lr, long.MaxValue) : now - _lastSearchKeyTick;
        _searchFastRun = delta is >= 0 and < 50 ? _searchFastRun + 1 : 0;
        if (quantityBox && _searchFastRun == 0)
            _quantityBoxBeforeScan = search.Text ?? ""; // начало возможной серии сканера: текст поля до первой цифры
        else if (!quantityBox && _searchFastRun == 0)
            _searchBoxBeforeScan = search.Text ?? ""; // 2026-12-03: то же для поля поиска каталога
        _lastSearchKeyTick = now;
        _lastSearchKeyRaw = raw;
        var handled = e.Handled;
        wedge.ProcessKeyDown(e);
        e.Handled = handled; // символ остаётся в поле — набор кассира не страдает
    }

    // Клавиши во всплывающем меню (MenuFlyout «Ещё» раскладок) идут по его собственному дереву и до окна кассы
    // не доходят — ловим их на корне всплывающего окна (один раз на приложение).
    private static bool _popupScanHookInstalled;

    private static void InstallPopupScanHook()
    {
        if (_popupScanHookInstalled)
            return;
        _popupScanHookInstalled = true;
        // 2026-10-21: на Android MainWindow — слой, а не TopLevel Avalonia (CS8121); всплывающих окон PopupRoot там нет.
#if !NURANDROID
        InputElement.KeyDownEvent.AddClassHandler<PopupRoot>((root, e) =>
        {
            if (root.ParentTopLevel is MainWindow main)
                main.OnPopupScanKey(root, e);
        }, RoutingStrategies.Tunnel);
#endif
    }

    private void OnPopupScanKey(PopupRoot popupRoot, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || ReferenceEquals(e, _scanKeySeenInTunnel))
            return;
        if (FocusManager?.GetFocusedElement() is TextBox)
            return;
        var completesScan = e.Key == Key.Enter && _barcodeInputService is AvaloniaKeyboardWedgeBarcodeService { HasCompleteScan: true };
        _scanKeySeenInTunnel = e;
        // Всплывающее окно могло забрать активность у окна кассы — готовый код всё равно наш (см. OnBarcodeScanned).
        _scanFromOwnPopup = completesScan;
        try
        {
            _barcodeInputService.ProcessKeyDown(e);
        }
        finally
        {
            _scanFromOwnPopup = false;
        }
        if (completesScan)
            ClosePopup(popupRoot);
    }

    /// <summary>Меню «Ещё» (MenuFlyout) закрывается своим Close(), остальное — через Popup.</summary>
    private static void ClosePopup(PopupRoot popupRoot)
    {
        if (popupRoot.Content is MenuBase menu)
            menu.Close();
        else
            (popupRoot.Parent as Popup)?.Close();
    }

    private bool _scanFromOwnPopup;

    /// <summary>Клавиша уже передана сканеру в OnScanEnterTunnel (всплывающее меню) — второй раз не передаём.</summary>
    private KeyEventArgs? _scanKeySeenInTunnel;

    private void OnBarcodeScanned(string barcode)
    {
        // IBarcodeInputService is a single shared instance: any window that reads a keystroke
        // (Warehouse, Return, etc.) raises this same event, and MainWindow stays subscribed for
        // its whole lifetime. Without this guard, scanning while another window has focus also
        // added the item to the cash register cart in the background.
        if (!IsActive && !_scanFromOwnPopup)
            return;

        // В очередь сканов, а не «положить в поле и нажать команду»: пока касса добавляла
        // предыдущий товар, команда была занята и быстрый второй скан терялся (2026-09-26).
        Dispatcher.UIThread.Post(() => _viewModel.Basket.EnqueueBarcode(barcode));
    }
}
