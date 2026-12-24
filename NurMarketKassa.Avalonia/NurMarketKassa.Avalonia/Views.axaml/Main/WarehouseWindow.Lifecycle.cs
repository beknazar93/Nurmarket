using System;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views.Analytics;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-11-06: В15г — часть класса WarehouseWindow (Lifecycle): перенесено из WarehouseWindow.axaml.cs без изменений логики.
public partial class WarehouseWindow
{
    private bool _loadedSubscribed;

    private async void Window_Loaded(object? sender, RoutedEventArgs e)
    {
        // AnalyticsOnly просят и уже существующий ярлык из "Финансов" (FinanceWindow.
        // NavigateToStock_Click), и он не знает про платную блокировку — если аналитика не
        // куплена, её вкладка теперь вообще скрыта (см. RefreshPaidFeatureVisibility), и слепо
        // прятать ещё и Товары/Ревизию/Списание оставило бы окно полностью пустым. Поэтому
        // AnalyticsOnly действует, только когда аналитика реально разблокирована.
        if (AnalyticsOnly && UserPreferences.Instance.WarehouseAnalyticsUnlocked)
        {
            ProductsTabItem.IsVisible = false;
            RevisionTabItem.IsVisible = false;
            WriteOffTabItem.IsVisible = false;
            if (_bulkTab != null)
                _bulkTab.IsVisible = false;
            if (_barcodesTab != null)
                _barcodesTab.IsVisible = false; // 2026-11-11: режим «только аналитика» — печати штрихкодов нет
            // Подсказка про сканер штрих-кода бессмысленна здесь — в этом режиме нет поиска
            // и редактирования товаров, только просмотр аналитики.
            ScanHintBorder.IsVisible = false;
        }

        // 2026-12-20 (журнал клиента 1.18.12: «закрытые разделы всё ещё в памяти: «warehouse»» 284 раза): Loaded приходит каждый раз, когда окно раздела показывают заново после «спрятали →
        // открыли», а отписка стоит один раз при закрытии — лишняя подписка на общий (одиночка) сервис сканера оставалась навсегда и держала закрытое окно. Подписываемся только один раз.
        if (!_loadedSubscribed)
        {
            _loadedSubscribed = true;
            _barcodeInputService.BarcodeScanned += OnBarcodeScanned;
            // 2026-11-05 (аудит №3, Д-6): акт списания, оформленный из другого окна (удаление товара, «± Остаток»), сразу виден на вкладке «Списание».
            Action onWriteOffAppended = () => Dispatcher.UIThread.Post(() => _viewModel.ReloadWriteOffHistory());
            WriteOffHistoryStore.Appended += onWriteOffAppended;
            Closed += (_, _) => WriteOffHistoryStore.Appended -= onWriteOffAppended;
        }
        try
        {
            await _viewModel.EnsureCatalogLoadedAsync().ConfigureAwait(true);
            RefreshWarehouseTotals();
            _viewModel.ReceivingLines.CollectionChanged += (_, _) => RefreshReceivingSummary();
            // 2026-10-24, ТЗ «Склад» (Б1): строка встаёт сверху, курсор — в «Принято» (WarehouseWindow.ReceivingScan.cs).
            _viewModel.ReceivingLineAdded += OnReceivingLineAdded;
            // 2026-10-06 (О-70): приёмка одежды по размерам — см. WarehouseWindow.Variants.cs.
            InitVariantReceiving();
            // 2026-10-06: редизайн «Товаров» — плитки сводки, фильтр наличия, сроки годности (WarehouseWindow.Redesign.cs).
            InitRedesign();
            // 2026-10-11: замечания тестировщика — крестики, «Очистить список», подсказки не «зависают» (WarehouseWindow.Fixes.cs).
            InitWarehouseFixes();
            // 2026-10-30, владелец: сортировка по клику на заголовок столбца (WarehouseWindow.Sort.cs).
            InitProductSort();
            // 2026-10-25, ТЗ «оприходование в фоне» (Q2): связь окна с очередью приходов (WarehouseWindow.ReceivingBg.cs).
            InitReceivingBackground();
            // 2026-10-20, этап П3: «В долг» — срок оплаты поставщику (WarehouseWindow.SupplierDebt.cs).
            InitSupplierDebtTerm();
            RefreshReceivingSummary();
            // 2026-11-01 (контрольный аудит, С2-32): по умолчанию «В долг» (было «Оплачено сразу» — деньги по ошибке уходили из кассы расходов); «Оплачено сразу» кассир выбирает явно, как в «Закупках».
            ReceivingDebtRadio.IsChecked = true;
            _viewModel.ReceivingPaidNow = false;
            InitSuppliersOffline(); // 2026-11-28: подпись «Нет связи — список поставщиков из сохранённой копии» (WarehouseWindow.SuppliersOffline.cs)
            _ = _viewModel.LoadReceivingSuppliersAsync();
            // 2026-11-11 (О-5): черновик неоконченной приёмки — автосохранение и «Продолжить / Начать заново» (WarehouseWindow.ReceivingDraft.cs).
            InitReceivingDraft();
            // 2026-10-24, пакет Р2: код извне идёт в открытую ревизию (строку-дубль в старой таблице больше не создаём).
            if (!string.IsNullOrWhiteSpace(InitialBarcode))
                RevisionExternalScan(InitialBarcode.Trim());
        }
        catch (Exception ex)
        {
            var loadFail = ServerOutageMonitor.FriendlyError(ex); // 2026-11-05 (С2-38): человеческий текст вместо сырого ex.Message
            PosMessageBox.Show(this, Tr.T($"Не удалось загрузить каталог: {loadFail}", $"Каталогду жүктөө мүмкүн болгон жок: {loadFail}", $"Could not load the catalog: {loadFail}", $"Katalog yüklenemedi: {loadFail}", $"Katalogni yuklab bo'lmadi: {loadFail}"), Tr.T("Склад", "Кампа", "Warehouse", "Depo", "Ombor"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        if (AnalyticsOnly && UserPreferences.Instance.WarehouseAnalyticsUnlocked)
            WarehouseTabs.SelectedItem = AnalyticsTabItem;
    }

    /// <summary>2026-10-04, клиент: «кнопка "обновить страницу" для склада» — товары и остатки заново с сервера
    /// (то же, что фоновая синхронизация каталога), затем таблица и итоги склада.</summary>
    private async void RefreshWarehouse_Click(object? sender, RoutedEventArgs e)
    {
        RefreshWarehouseButton.IsEnabled = false;
        // 2026-10-11, тестировщик (склад.md, 1): «непонятно — обновляет или завис». Значок крутится, рядом с поиском — «Загружаю… N с».
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var spinAngle = RefreshWarehouseIcon.RenderTransform as Avalonia.Media.RotateTransform;
        var spin = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        spin.Tick += (_, _) =>
        {
            if (spinAngle is not null)
                spinAngle.Angle = (spinAngle.Angle + 12) % 360;
            ProductCountLoading.Text = Tr.T("Загружаю товары с сервера… ", "Товарларды серверден жүктөп жатам… ", "Loading products from the server… ",
                "Ürünler sunucudan yükleniyor… ", "Mahsulotlar serverdan yuklanmoqda… ") + $"{watch.Elapsed.TotalSeconds:0} " + Tr.T("с", "сек", "s", "sn", "s");
        };
        RefreshWarehouseText.Text = Tr.T("Обновляю…", "Жаңыртып жатам…", "Refreshing…", "Yenileniyor…", "Yangilanmoqda…");
        ProductCountLabel.IsVisible = false;
        ProductCountLoading.IsVisible = true;
        // 2026-12-20 (утечка «warehouse»): таймер 30 мс стоит на потоке интерфейса и держит окно; если запрос завис, а окно закрыли — таймер не должен жить дальше.
        EventHandler stopSpinOnClose = (_, _) => spin.Stop();
        Closed += stopSpinOnClose;
        spin.Start();
        try
        {
            // 2026-10-30 (15 тыс. товаров): сначала лента изменений (секунды; общий путь программы — без второй параллельной полной загрузки),
            // таблица перестраивается сразу; полная сверка всего каталога (155 страниц, ~3 мин) — в фоне, если её не было 10 мин, с «Загружено N из M».
            // 2026-11-07 («при каждом изменении товара весь склад загружается заново»): «Обновить» — сначала быстрый путь (лента + последние изменённые, секунды), как кнопка в кассе;
            // нельзя (нет связи/ленты, идёт полная загрузка) — прежний общий путь (лента, а полная загрузка — если ленты нет).
            CatalogSyncResult? quick = null;
            try { quick = await (App.AppHost?.Services.GetService<ICatalogCacheService>()?.QuickRefreshAsync() ?? Task.FromResult<CatalogSyncResult?>(null)).ConfigureAwait(true); }
            catch (Exception qex) when (qex is not OperationCanceledException and not OutOfMemoryException) { PosLogger.Log($"Склад: быстрое обновление не вышло ({qex.Message}).", "CATALOG"); }
            var result = quick ?? await CatalogCacheService.SyncCatalogFullAsync().ConfigureAwait(true);
            if (result.Success)
                CatalogCacheService.NotifyCatalogChanged();
            else
                PosLogger.Log($"Склад: обновление с сервера не удалось ({result.ErrorMessage}) — показан локальный каталог.", "CATALOG");
            await _viewModel.EnsureCatalogLoadedAsync().ConfigureAwait(true);
            RefreshWarehouseTotals();
            if (result.Success && CatalogCacheService.RequestBackgroundFullReload?.Invoke() is { } fullReload)
                _ = TrackBackgroundFullReloadAsync(fullReload);
            // 2026-10-06: и сроки годности — заново с сервера.
            _ = RefreshExpiryAsync(force: true);
            // Удачное обновление видно по таблице — окно-сообщение только если сервер не ответил.
            if (!result.Success)
                App.AppHost?.Services.GetService<IUserPrompts>()?.ShowToast(
                    Tr.T("Сервер не ответил — показаны данные этого компьютера.", "Сервер жооп берген жок — бул компьютердеги маалыматтар көрсөтүлдү.", "The server did not respond — showing this computer's data.", "Sunucu yanıt vermedi — bu bilgisayardaki veriler gösteriliyor.", "Server javob bermadi — shu kompyuterdagi ma'lumotlar ko'rsatildi."),
                    isWarning: true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Склад: обновление упало: {ex.Message}", "CATALOG");
        }
        finally
        {
            spin.Stop();
            Closed -= stopSpinOnClose;
            if (spinAngle is not null)
                spinAngle.Angle = 0;
            RefreshWarehouseText.Text = this.TryFindResource("warehouse.refresh", out var refreshLabel) && refreshLabel is string label
                ? label
                : Tr.T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash");
            ProductCountLoading.IsVisible = false;
            ProductCountLabel.IsVisible = true;
            RefreshWarehouseButton.IsEnabled = true;
        }
    }

    public void FocusWithBarcode(string? barcode)
    {
        if (!string.IsNullOrWhiteSpace(barcode))
            RevisionExternalScan(barcode.Trim());
        Activate();
        Focus();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _stockAbcCts?.Cancel();
        _barcodeInputService.BarcodeScanned -= OnBarcodeScanned;
        // 2026-10-24, пакет Р2: подсчёт ревизии сохраняется черновиком, замок «открыта в другой программе» снимается.
        // 2026-10-27 (утечки): сбой в ревизии не должен оставлять окно в статическом списке «Приходов в фоне» и подписанным на очередь.
        try { RevisionOnWindowClosed(); }
        finally { ReceivingBackgroundOnClosed(); }
        // 2026-10-23: список «Массового добавления» не теряется — последний вид сохраняется черновиком.
        _bulk.SaveDraftNow();
    }

    /// <summary>Сканер штрих-кодов — это просто клавиатура: если фокус завис в поле поиска
    /// (кассир кликнул туда, а потом сразу сканирует, не кликнув мимо), символы штрих-кода
    /// печатаются как текст в это поле вместо перехвата сканером — Window_KeyDown ниже
    /// специально пропускает обработку, пока фокус в TextBox. Esc — быстрый, заметный способ
    /// вернуть фокус на окно самому, не переключая вкладки туда-обратно.</summary>
    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        // 2026-10-21: Enter в поиске «Товаров», ревизии и списания — найти по коду, как касса (склад не находит товар
        // по скану): сканер пишет код в поле и жмёт Enter, а здесь Enter раньше ничего не делал.
        if (e.Key == Key.Enter && sender is TextBox enterBox)
        {
            HandleSearchEnter(enterBox, e);
            return;
        }

        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        if (sender is TextBox tb)
            tb.Text = "";
        Focus();
    }

    /// <summary>Фильтр "Единица продажи" (2026-09-07) — четыре радиокнопки над таблицей Склада,
    /// см. WarehouseViewModel.SetSaleUnitFilter.</summary>
    private void SaleUnitFilter_Changed(object? sender, RoutedEventArgs e)
    {
        var filter = sender switch
        {
            _ when ReferenceEquals(sender, SaleUnitWeightRadio) => "weight",
            _ when ReferenceEquals(sender, SaleUnitPieceRadio) => "piece",
            _ when ReferenceEquals(sender, SaleUnitPiecePackageRadio) => "piecepackage",
            _ => "all",
        };
        _viewModel.SetSaleUnitFilter(filter);
    }

    /// <summary>Сканер в окне склада (2026-09-26, жалоба «невозможно сразу сканировать следующий
    /// товар» в приёмке). Раньше обработчик стоял на обычной (всплывающей) фазе и молчал, пока фокус
    /// в любом текстовом поле. Отсюда два тупика:
    /// • фокус на строке таблицы — Enter сканера съедала сама таблица (переход на строку ниже), скан
    ///   не завершался;
    /// • фокус в поле количества или в ячейке таблицы — штрихкод печатался прямо туда
    ///   («12» превращалось в «122990000…»).
    /// Теперь обработчик туннельный — видит клавиши раньше таблицы. Вне текстового поля работает
    /// общий сервис сканера. Внутри поля — строгая проверка: скан это только очень быстрый набор
    /// (символы чаще раза в 40 мс), человек так не печатает, поэтому обычный ввод названия и цен не
    /// страдает (ср. живую ошибку 2026-09-16 в AvaloniaKeyboardWedgeBarcodeService). Когда скан
    /// распознан, поле возвращается к тексту, который был в нём до скана.</summary>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        var focused = FocusManager?.GetFocusedElement();
        if (focused is not TextBox box)
        {
            _barcodeInputService.ProcessKeyDown(e);
            return;
        }

        // Внутри полей скан перехватываем только в приёмке. На других вкладках скан в поле поиска —
        // обычный способ найти товар по штрихкоду, его не трогаем. Поле скана приёмки ловит скан
        // само: Enter, подсказки по названию.
        // 2026-10-23: «Массовое добавление» — тоже перехват (штрихкод не должен попасть в «Название» или цену); своего поля скана там нет.
        var inBulk = _bulkTab != null && ReferenceEquals(WarehouseTabs.SelectedItem, _bulkTab);
        // 2026-10-24, пакет Р2: на «Ревизии» перехват тоже — иначе штрихкод печатался бы в поле «Факт». Поле «Скан / поиск» ловит скан само (Enter).
        var inRevision = ReferenceEquals(WarehouseTabs.SelectedItem, RevisionTabItem);
        if (inRevision)
        {
            if (!RevisionNeedsFieldScanIntercept(box))
                return;
        }
        else if (!inBulk && (!ReferenceEquals(WarehouseTabs.SelectedItem, ReceivingTabItem) || ReferenceEquals(box, ReceivingScanBox)))
            return;

        HandleScanInsideField(box, e);
    }

    // Порог между символами скана. Меряется по обработке на UI-потоке, а не по самому сканеру:
    // окно может подтормозить, поэтому с запасом — 50 мс (человек так быстро три клавиши подряд
    // не нажимает). Enter после уже опознанного скана ждём дольше — до 150 мс: в первой проверке
    // 2026-09-26 скан не распознался именно из-за паузы перед Enter.
    private const int FieldScanIntervalMs = 50;
    private const int FieldScanEnterMs = 150;
    private long _fieldScanLastTick;
    private ulong? _fieldScanLastRaw; // 2026-10-24: метка времени нажатия (не обработки) — при подтормаживании окна пачка клавиш не выглядит «быстрой»
    private int _fieldScanCaret;
    private string _fieldScanBuffer = "";
    private int _fieldScanFastRun;
    private TextBox? _fieldScanBox;
    private string? _fieldScanSnapshot;

    private void HandleScanInsideField(TextBox box, KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        if (mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Alt) || mods.HasFlag(KeyModifiers.Meta))
            return;

        var now = Environment.TickCount64;
        // 2026-10-24, владелец: «в полях вводится только 2 символа и перестаёт» — паузу меряем по времени нажатия клавиши
        // (как в AvaloniaKeyboardWedgeBarcodeService), а не по времени обработки: клавиши в очереди идут пачкой.
        var raw = AvaloniaKeyboardWedgeBarcodeService.KeyPressTimestamp();
        var sinceLast = raw is { } rawTs && _fieldScanLastRaw is { } lastRawTs && rawTs >= lastRawTs
            ? (long)Math.Min(rawTs - lastRawTs, long.MaxValue)
            : now - _fieldScanLastTick;
        var sameBurst = _fieldScanBuffer.Length > 0 && ReferenceEquals(box, _fieldScanBox);
        var fast = sameBurst && sinceLast is >= 0 and <= FieldScanIntervalMs;
        _fieldScanLastTick = now;
        _fieldScanLastRaw = raw;

        if (e.Key == Key.Enter)
        {
            if (sameBurst && sinceLast is >= 0 and <= FieldScanEnterMs
                && _fieldScanBuffer.Length >= 4 && _fieldScanFastRun >= 2)
            {
                e.Handled = true;
                var code = _fieldScanBuffer;
                // Первые символы скана успели напечататься в поле — возвращаем его как было.
                box.Text = _fieldScanSnapshot;
                box.CaretIndex = Math.Min(_fieldScanCaret, box.Text?.Length ?? 0);
                ResetFieldScan();
                OnBarcodeScanned(code);
                return;
            }

            ResetFieldScan();
            return;
        }

        var ch = ScanChar(e.Key, mods.HasFlag(KeyModifiers.Shift));
        if (ch is null)
        {
            ResetFieldScan();
            return;
        }

        if (fast)
        {
            _fieldScanFastRun++;
        }
        else
        {
            _fieldScanBuffer = "";
            _fieldScanFastRun = 0;
            _fieldScanBox = box;
            _fieldScanSnapshot = box.Text;
            _fieldScanCaret = box.CaretIndex;
        }

        // 2026-10-24: символы в поле не глушим (раньше с 3-го быстрого e.Handled = true — в Windows символ не доходил до поля);
        // скан распознаётся только по Enter выше, и тогда поле возвращается к тексту до серии.
        _fieldScanBuffer += ch;
    }

    private void ResetFieldScan()
    {
        _fieldScanBuffer = "";
        _fieldScanFastRun = 0;
        _fieldScanBox = null;
        _fieldScanSnapshot = null;
    }

    private static string? ScanChar(Key key, bool shift)
    {
        if (key is >= Key.D0 and <= Key.D9)
            return ((char)('0' + (key - Key.D0))).ToString();
        if (key is >= Key.NumPad0 and <= Key.NumPad9)
            return ((char)('0' + (key - Key.NumPad0))).ToString();
        if (key is >= Key.A and <= Key.Z)
        {
            var c = (char)('a' + (key - Key.A));
            return shift ? char.ToUpperInvariant(c).ToString() : c.ToString();
        }
        if (key is Key.OemMinus or Key.Subtract)
            return "-";
        if (key is Key.OemPeriod or Key.Decimal)
            return ".";
        return null;
    }

    /// <summary>2026-10-04, Android: камера аппарата как сканер — код приходит как скан USB-сканера (OnBarcodeScanned).</summary>
    private async void CameraScanButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await NurMarketKassa.AvaloniaHost.Controls.CameraScanButton.ClickAsScanAsync((Avalonia.Controls.Control)sender!).ConfigureAwait(true);

    private void OnBarcodeScanned(string barcode)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // 2026-10-26 (приёмка, Д-1): над складом открыто окно-диалог (карточка товара и т.п.) — скан принадлежит ему, склад его
            // не обрабатывает. Раньше скан кода в «Наименовании» карточки ещё и искался на «Товарах» («Товар не найден» после закрытия)
            // или добавлял строку в «Приёмку»/«Массовое добавление». Окна без активации (плашки, IsActive = false) скан не блокируют.
            if (OwnedWindows.Any(w => w.IsVisible && w.IsActive))
                return;

            // Вкладку узнаём по ней самой, а не по номеру. Раньше здесь стояли номера
            // (1 = Ревизия, остальное — Списание), и с появлением «Приёмки» и «Перемещения»
            // скан в приёмке уходил строкой ревизии, а скан в ревизии — в списание.
            var selected = WarehouseTabs.SelectedItem;
            // 2026-10-21: на «Товарах» скан (фокус не в поле) раньше молча пропадал — теперь ищет товар в списке.
            if (ReferenceEquals(selected, ProductsTabItem))
            {
                _ = FindScannedInProductsAsync(barcode);
                return;
            }

            if (ReferenceEquals(selected, ReceivingTabItem))
            {
                // Поле приёмки само ловит скан по Enter — второй раз его не добавляем.
                if (!ReceivingScanBox.IsFocused)
                    _ = ScanIntoReceivingAsync(barcode);
                return;
            }

            if (_bulkTab != null && ReferenceEquals(selected, _bulkTab))
            {
                _ = _bulk.ScanAsync(barcode);
                return;
            }

            if (ReferenceEquals(selected, RevisionTabItem))
            {
                RevisionOnScanned(barcode);
                return;
            }

            if (ReferenceEquals(selected, WriteOffTabItem))
            {
                _viewModel.HandleBarcodeScan(barcode, isRevisionTab: false);
                WriteOffQuantityBox?.Focus();
            }
        });
    }

    /// <summary>2026-11-22 (владелец: «при нажатии на печать этикетки выводил настройки и печать, либо открывал штрихкоды с выбранным товаром»): пункт «Печать этикетки»
    /// в меню «⋯» товара больше не печатает молча — открывает вкладку «Штрихкоды» с этим товаром (там копии, размер, принтер, предпросмотр и «Печать»).
    /// Если товар отмечен галочкой вместе с другими — открываются все отмеченные. 2026-12-04: вместо вкладки — отдельное окно печати только с этими товарами
    /// (<see cref="OpenPickedLabelsAsync"/>); права и покупку проверяет оно.</summary>
    private void QuickLabel_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CatalogProductTileVm product })
            return;

        _ = OpenPickedLabelsAsync(LabelMenuTargets(product));
    }

    /// <summary>Какие товары передать в печать из пункта «Печать этикетки»: отмеченные галочкой (если среди них этот товар и их больше одного) или только этот.</summary>
    public IReadOnlyList<string> LabelMenuTargets(CatalogProductTileVm product)
        => _printPicked.Count > 1 && _printPicked.Contains(product.Id) ? _printPicked.ToList() : new List<string> { product.Id };

    // 2026-11-21 (владелец: «редакторы — в одну вкладку»): обработчиков «Этикетка…», «Ценник», «Печать ценников (N)», «Редактор этикетки»
    // здесь больше нет — печать, редактор и шаблоны только на вкладке «Ценники и штрихкоды» (WarehouseWindow.Barcodes.cs).

    private void BulkImport_Click(object? sender, RoutedEventArgs e)
    {
        if (!ImportAccess.Allowed) // 2026-11-21: импорт — только в программе владельца
            return;
        if (!NurMarketKassa.AvaloniaHost.Services.PaidToolGate.Ensure(NurMarketKassa.Services.PaidTool.WhBulkImport, this)) // 2026-12-11: платный инструмент склада
            return;
        // 2026-11-05 (аудит №3, С2-28): мастер загрузки создаёт и правит сотни товаров — по праву «Склад: редактирование», как остальные правки склада.
        if (!EnsureCanEditProducts())
            return;
        BulkImportWizardWindow.Open(this);
    }


}
