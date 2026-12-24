// 2026-12-18 (волна 2 аудита): вынесено из BasketPanelViewModel.cs без изменений — пересчёт строк и итогов чека, второй дисплей, служебные пересчёты
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.ViewModels.Main;

public sealed partial class BasketPanelViewModel
{
    /// <summary>Единица штучной строки чека — из карточки товара. 2026-09-24: раньше всегда
    /// «шт», и кабель, проданный метрами, печатался как «1 шт».</summary>
    private string LineUnit(string? productId, string? barcode)
    {
        var tile = string.IsNullOrWhiteSpace(productId)
            ? null
            : LocalProductRepository.Instance.TryGetTileById(productId);
        if (tile is null && !string.IsNullOrWhiteSpace(barcode))
            tile = _catalogLookup?.Invoke(barcode);

        var unit = tile?.Unit?.Trim();
        // «шт» — служебное значение кассы (см. ProductUnitNormalizer), на экран — на языке интерфейса;
        // единицы с сервера («м», «л», «уп») показываются как есть.
        return string.IsNullOrEmpty(unit) || unit is "кг" or "kg" or "шт"
            ? Tr.T("шт", "даана", "pcs", "adet", "dona")
            : unit;
    }

    /// <summary>2026-10-20, живая проверка (большой чек медленный): строки и итог одним вызовом. Строки больше не
    /// сохраняют снимок, не перестраивают вкладки и не обновляют экран покупателя — сразу за ними это делает
    /// UpdateCartTotals уже с новым итогом (раньше всё делалось дважды, первый раз — со старым итогом).</summary>
    private void SyncLinesAndTotals()
    {
        _totalsFollowLines = true;
        try
        {
            SyncLinesFromCart();
        }
        finally
        {
            _totalsFollowLines = false;
        }
        UpdateCartTotals();
    }

    private bool _totalsFollowLines;

    private void SyncLinesFromCart()
    {
        ApplyBazaarVolumePrices(); // 2026-11-21 («Базар», цена по количеству): цены строк по ступеням — до сборки строк экрана
        _suppressTabRebuild = true;
        try
        {
            // 2026-10-20, живая проверка: строки стирались и создавались заново на каждый скан (при 275 строках —
            // сотни событий списка и пересоздание всех строк на экране, ~1 с до нового итога). Теперь новые строки
            // собираются отдельно, а в Lines меняется только то, что отличается (ObservableListPatch): содержимое
            // то же, что раньше. Лимиты остатка в пакете LookupBatch считаются один раз на товар.
            using var lookups = LookupBatch.Begin();
            var fresh = new List<CartLineItemVm>();
            var itemNumber = 1;
            // 2026-10-03: строки по оптовой цене (is_wholesale в строке чека).
            var wholesaleIds = new HashSet<string>(StringComparer.Ordinal);
            var volumeNotes = BazaarVolumeNotes(); // 2026-11-21 («Базар»): подпись «Опт от N — цена» под строкой
            // 2026-11-27 (акции v2): «Акция «2+1»: −123,00» под строкой — в той же подписи (после «Опт от N», если есть).
            foreach (var (noteId, promoNote) in PromoLineNotes())
                volumeNotes[noteId] = volumeNotes.TryGetValue(noteId, out var vn) && !string.IsNullOrWhiteSpace(vn) ? vn + " · " + promoNote : promoNote;
            var showHaggle = ShowHaggle;
            // 2026-12-19 («Учёт мяса по тушам»): кнопка «Туша…» и выбранные туши строк; список туш — из кэша, устарел — перечитывается в фоне (кнопка появится после ответа).
            var carcassesOn = ServerCarcasses.IsAvailable;
            var carcassChoices = carcassesOn ? CarcassChoices() : new Dictionary<string, (string Id, string? Number)>();
            RefreshCarcassesInBackground();
            var manualIds = new HashSet<string>(StringComparer.Ordinal); // 2026-12-03: строки с ценой, введённой кассиром
            if (_cart.HasCart && _cart.Root.ValueKind == JsonValueKind.Object)
                foreach (var it in CartDisplayHelper.EnumerateItems(_cart.Root))
                {
                    if (it.TryGetProperty("is_wholesale", out var w) && w.ValueKind == JsonValueKind.True && CartDisplayHelper.TryItemId(it) is { } wid)
                        wholesaleIds.Add(wid);
                    if (ReceiptSnapshotCartEditor.ManualPriceWas(it) is { } was && CartDisplayHelper.TryItemId(it) is { } mid)
                    {
                        manualIds.Add(mid);
                        var note = ReceiptSnapshotCartEditor.ManualPriceNote(was);
                        volumeNotes[mid] = volumeNotes.TryGetValue(mid, out var other) && !string.IsNullOrWhiteSpace(other) ? note + " · " + other : note;
                    }
                }
            foreach (var item in _cart.Items)
            {
                // Insert at the top: the cashier scans items in sequence and wants the most
                // recently added one visible without scrolling, not buried at the bottom.
                // ItemNumber still follows scan order (#1 = first item), only the row position flips.
                fresh.Insert(0, new CartLineItemVm
                {
                    ItemNumber = Math.Min(itemNumber++, 99999),
                    ItemId = item.Id ?? "",
                    ProductId = item.ProductId ?? "",
                    Barcode = item.Barcode ?? "",
                    Code = string.IsNullOrWhiteSpace(item.Barcode)
                        ? ""
                        : _catalogLookup?.Invoke(item.Barcode)?.Article ?? "",
                    Title = item.Name,
                    Unit = item.MustWeigh ? Tr.T("кг", "кг", "kg", "kg", "kg") : LineUnit(item.ProductId, item.Barcode),
                    UnitPrice = (double)item.UnitPrice,
                    IsWeight = item.MustWeigh,
                    // 2026-10-26 (ХМ2): шаг дробной единицы «Хозтоваров» для кнопки «+» (null — как раньше, 1 или 0.1 кг).
                    FractionalStep = QuantityRules.Active && !item.MustWeigh && string.IsNullOrEmpty(item.SalePackageId)
                        ? (double?)QuantityRules.ForUnit(LineUnit(item.ProductId, item.Barcode))?.Step
                        : null,
                    SalePackageId = item.SalePackageId,
                    MaxStockQuantity = string.IsNullOrWhiteSpace(item.ProductId)
                        ? null
                        : _stockLimitLookup?.Invoke(item.ProductId, item.SalePackageId),
                    Quantity = item.Quantity,
                    LineTotal = (double)item.LineTotal,
                    DiscountAmount = (double)item.LineDiscount,
                    DiscountPercent = item.DiscountPercent is { } percent ? (double)percent : null,
                    FixedDiscountAmount = item.FixedDiscountAmount is { } fixedAmount ? (double)fixedAmount : null,
                    PromoBasePrice = item.PromoBasePrice,
                    IsWholesale = wholesaleIds.Contains(item.Id ?? ""),
                    IsManualPrice = manualIds.Contains(item.Id ?? ""),
                    WholesaleCommand = WholesaleLineCommand,
                    PriceNote = volumeNotes.TryGetValue(item.Id ?? "", out var volumeNote) ? volumeNote : "",
                    ShowHaggle = showHaggle,
                    HaggleCommand = showHaggle ? HaggleLineCommand : null,
                    CanPickCarcass = CanPickCarcassFor(item.ProductId, item.Id is { } cid && carcassChoices.ContainsKey(cid), carcassesOn),
                    CarcassId = item.Id is { } carcassItemId && carcassChoices.TryGetValue(carcassItemId, out var chosenCarcass) ? chosenCarcass.Id : null,
                    CarcassNumber = item.Id is { } carcassNumberItemId && carcassChoices.TryGetValue(carcassNumberItemId, out var chosenCarcassNumber) ? chosenCarcassNumber.Number : null,
                    CarcassCommand = carcassesOn || (item.Id is { } carcassCmdItemId && carcassChoices.ContainsKey(carcassCmdItemId)) ? CarcassLineCommand : null, // 2026-12-22 (ревью Н-30): снять выбор туши можно и при выключенном модуле
                    RemoveCommand = RemoveLineCommand,
                    RemoveBusyNotice = NotifyRemoveLineBusy,
                    IncreaseCommand = IncreaseQuantityCommand,
                    DecreaseCommand = DecreaseQuantityCommand,
                    WeighCommand = WeighLineCommand,
                    VariantId = item.VariantId,
                    ChangeVariantCommand = ChangeVariantLineCommand,
                    DiscountCommand = LineDiscountCommand,
                    SetQuantityCommand = SetQuantityCommand,
                });
            }
            // 2026-12-13 (аудит 13.12, А-7): кассир набрал количество в поле строки, но ещё не нажал Enter — фоновая пересборка чека (акции, цены, скан другого товара)
            // создавала строку с «чистым» полем и затирала набранное; теперь набранный текст переносится на новую строку (если само количество не менялось),
            // а строка, у которой ничего кроме него не изменилось, остаётся прежним объектом.
            CarryTypedQuantity(fresh);
            ObservableListPatch.Apply(Lines, fresh, SameLine);
        }
        finally
        {
            _suppressTabRebuild = false;
        }

        UpdateLossMarks();
        ApplyWholesaleModeToNewLines();
        RaiseCartCommands();
        if (_totalsFollowLines)
            return;
        PersistActiveSessionSnapshot();
        RebuildReceiptTabs();
        PushCustomerDisplay();
    }

    /// <summary>2026-12-13 (аудит 13.12, А-7): недонабранное количество («1» на пути к «12») из старой строки переносится в новую строку той же позиции.
    /// Переносим только если количество самой позиции не поменялось: «+», «−» и ввод через Enter сбрасывают поле к новому количеству, как и раньше.</summary>
    private void CarryTypedQuantity(List<CartLineItemVm> fresh)
    {
        foreach (var old in Lines)
        {
            if (old.ItemId.Length == 0 || string.Equals(old.QuantityInput, old.QuantityDisplay, StringComparison.Ordinal))
                continue;
            var match = fresh.FirstOrDefault(f => string.Equals(f.ItemId, old.ItemId, StringComparison.Ordinal));
            if (match is not null && match.Quantity.Equals(old.Quantity))
                match.QuantityInput = old.QuantityInput;
        }
    }

    /// <summary>2026-10-20: строка чека не изменилась — все данные, из которых она собрана, те же (в списке остаётся
    /// старый объект). Убыток/опт строки пересчитывает UpdateLossMarks после каждой перестройки.</summary>
    private static bool SameLine(CartLineItemVm a, CartLineItemVm b) =>
        a.ItemNumber == b.ItemNumber
        && a.ItemId == b.ItemId
        && a.ProductId == b.ProductId
        && a.Barcode == b.Barcode
        && a.Code == b.Code
        && a.Title == b.Title
        && a.Unit == b.Unit
        && a.UnitPrice.Equals(b.UnitPrice)
        && a.IsWeight == b.IsWeight
        && a.SalePackageId == b.SalePackageId
        && Nullable.Equals(a.MaxStockQuantity, b.MaxStockQuantity)
        && a.Quantity.Equals(b.Quantity)
        && a.LineTotal.Equals(b.LineTotal)
        && a.DiscountAmount.Equals(b.DiscountAmount)
        && Nullable.Equals(a.DiscountPercent, b.DiscountPercent)
        && Nullable.Equals(a.FixedDiscountAmount, b.FixedDiscountAmount)
        && Nullable.Equals(a.PromoBasePrice, b.PromoBasePrice)
        && a.IsWholesale == b.IsWholesale
        && a.IsManualPrice == b.IsManualPrice
        && a.PriceNote == b.PriceNote
        && a.ShowHaggle == b.ShowHaggle
        && a.CanPickCarcass == b.CanPickCarcass
        && a.CarcassId == b.CarcassId
        && a.CarcassNumber == b.CarcassNumber
        && a.VariantId == b.VariantId
        && a.QuantityInput == b.QuantityInput;

    private void UpdateCartTotals()
    {
        if (!_cart.HasCart)
        {
            Subtotal = 0;
            Discount = 0;
            OrderDiscountAmount = 0;
            SetRounding(0m, false);
            Total = 0;
            LineCount = 0;
            TotalQuantity = 0;
            PersistActiveSessionSnapshot();
            RebuildReceiptTabs();
            PushCustomerDisplay();
            RefreshPromotionsUi(); // 2026-11-27: пустой чек — подсказки акций убрать
            return;
        }

        SyncOrderDiscountFromCart();
        UpdateLossMarks();
        var totals = CartTotalsCalculator.Calculate(_cart.Root);
        Subtotal = totals.Subtotal;
        Discount = totals.LineDiscounts + totals.OrderDiscount;
        OrderDiscountAmount = totals.OrderDiscount;
        OnPropertyChanged(nameof(OrderDiscountText)); // 2026-12-10: подпись зависит от купона вкладки (смена вкладки, снятие купона)
        SetRounding(totals.RoundingAdjustment, totals.HasWeighedLines);
        Total = totals.TotalDue;
        LineCount = totals.LineCount;
        TotalQuantity = _cart.TotalQuantity;
        PersistActiveSessionSnapshot();
        RebuildReceiptTabs();
        PushCustomerDisplay();
        RefreshPromotionsUi(); // 2026-11-27 (акции v2): подсказки над чеком и сверка итога с сервером (pos/quote/)
    }

    private void SyncOrderDiscountFromCart()
    {
        _orderDiscountPercent = "";
        _orderDiscountSum = "";
        if (!_cart.HasCart || _cart.Root.ValueKind != JsonValueKind.Object)
            return;

        if (_cart.Root.TryGetProperty("order_discount_percent", out var percent)
            && JsonNumericReader.TryToDouble(percent, out var percentValue)
            && percentValue > 0)
        {
            _orderDiscountPercent = percentValue.ToString("0.##", CultureInfo.InvariantCulture);
            return;
        }

        if (_cart.Root.TryGetProperty("order_discount_total", out var total)
            && JsonNumericReader.TryToDouble(total, out var totalValue)
            && totalValue > 0)
        {
            _orderDiscountSum = totalValue.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }

    private void PushCustomerDisplay()
    {
        // 2026-10-26: итог оплаты теперь держится дольше (настройка «Очистить экран через»), а следующий покупатель может начать
        // сканировать раньше — как только в чеке появились товары, итог прошлой оплаты убираем сразу.
        if (_customerDisplayShowsPayment && Lines.Count > 0)
        {
            ForgetPaymentOnCustomerDisplay();
            _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
        }

        _customerDisplay.UpdateCart(new CustomerDisplayCartSnapshot
        {
            Lines = Lines.Select(line => new CustomerDisplayLine
            {
                Title = line.Title,
                Barcode = line.Barcode,
                ImageUrl = CustomerDisplayImageUrl(line.ProductId),
                Quantity = line.Quantity,
                Unit = line.Unit,
                LineTotal = line.LineTotal,
                LineDiscount = Math.Max(0, line.UnitPrice * line.Quantity - line.LineTotal), // 2026-10-27 (Н-1)
            }).ToList(),
            Subtotal = Subtotal,
            // 2026-10-27 (аудит кассы, В-2): пока открыто окно оплаты — скидка и «к оплате» из окна (скидка на чек, бонусы, безнал смешанной).
            Discount = _checkoutDisplayDiscount ?? Discount,
            Total = _checkoutDisplayDue ?? Total,
            CashReceived = _lastCashReceivedForDisplay,
            ChangeDue = _lastChangeDueForDisplay,
            PaidAmount = _lastPaidAmountForDisplay,
        });

        // Отдельный дисплей цены на COM-порту (2026-09-04, не второй монитор) — тот же хук,
        // что обновляет второй монитор покупателя, чтобы оба всегда показывали одну сумму.
        PoleDisplayService.Instance.ShowTotal(_checkoutDisplayDue ?? Total, Lines.Count);
    }

    // 2026-10-27 (аудит кассы, В-2): сумма и скидка из открытого окна оплаты для экрана покупателя / QR / дисплея цены.
    // Живёт от открытия окна до результата оплаты; всё — на UI-потоке. Деньги и запрос оплаты не затрагивает (только показ).
    private CheckoutViewModel? _checkoutDisplayVm;
    private double? _checkoutDisplayDue;
    private double? _checkoutDisplayDiscount;

    private void AttachCheckoutDisplay(CheckoutViewModel vm)
    {
        _checkoutDisplayVm = vm;
        vm.CustomerDisplayAmountChanged += () => _dispatcher.Post(() =>
        {
            if (!ReferenceEquals(_checkoutDisplayVm, vm))
                return;
            _checkoutDisplayDue = vm.CustomerDisplayAmountDue;
            _checkoutDisplayDiscount = vm.CustomerDisplayDiscount;
            PushCustomerDisplay();
        });
    }

    /// <summary>Окно оплаты закончилось (оплата, отмена, ошибка): экран покупателя снова показывает чек. Вызывать на UI-потоке.</summary>
    private void ClearCheckoutDisplay(bool push)
    {
        _checkoutDisplayVm = null;
        if (_checkoutDisplayDue is null && _checkoutDisplayDiscount is null)
            return;
        _checkoutDisplayDue = null;
        _checkoutDisplayDiscount = null;
        if (push)
            PushCustomerDisplay();
    }

    /// <summary>Фото позиции для экрана покупателя (2026-09-28, виды «Карточки» и «Профи» показывают
    /// позиции с фото): локальный файл, если каталог его уже скачал, иначе адрес картинки — экран
    /// сам найдёт её в кэше миниатюр. Ошибка здесь не должна мешать продаже — тогда просто без фото.</summary>
    private static string? CustomerDisplayImageUrl(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return null;
        try
        {
            var tile = LocalProductRepository.Instance.TryGetTileById(productId);
            return string.IsNullOrWhiteSpace(tile?.ProductImagePath) ? tile?.ImageUrl : tile!.ProductImagePath;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>2026-11-01 (К-07): предел количества в одной строке чека; больше — почти наверняка штрихкод в поле количества.</summary>
    private const double MaxLineQuantity = 10000;

    /// <summary>2026-11-01 (живая регрессия Р-4): отказ по количеству — жёлтая плашка-предупреждение (зелёный CartMessage читается как успех);
    /// нет главного окна — старый путь через сообщение корзины.</summary>
    private void ShowQuantityWarning(string message)
    {
        if (!MainStatusViewModel.TryShowInfoToast(message, warning: true))
            CartMessage = message;
    }

    private static string QuantityTooLargeMessage() => Tr.T(
        "Количество больше 10 000 — похоже, в поле попал штрихкод. Введите количество вручную.",
        "Саны 10 000ден ашык — талаага штрихкод түшкөн окшойт. Санды кол менен киргизиңиз.",
        "The quantity is over 10,000 — a barcode probably got into the field. Enter the quantity by hand.",
        "Miktar 10.000'den fazla — alana muhtemelen bir barkod girdi. Miktarı elle girin.",
        "Miqdor 10 000 dan ko'p — maydonga shtrix-kod tushgan ko'rinadi. Miqdorni qo'lda kiriting.");

    /// <param name="rule">2026-10-26 (ХМ2): правило дробной единицы «Хозтоваров» (м, м², л) — шаг и минимум вместо целого; null — как раньше.</param>
    private static double ParseQuantity(string? raw, bool mustWeigh, QuantityRule? rule = null)
    {
        if (!double.TryParse(raw?.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var qty)
            || qty <= 0)
            qty = 1;

        if (!mustWeigh && rule != null)
            return QuantityRules.Normalize(qty, rule);
        return mustWeigh ? Math.Round(qty, 3) : Math.Round(qty, 0, MidpointRounding.AwayFromZero);
    }

    /// <summary>2026-10-26 (ХМ2): правило дробного количества для строки чека; null — весовая, поштучная из упаковки,
    /// не «Хозтовары» или единица целая (всё как раньше).</summary>
    private static QuantityRule? FractionalRule(CartLineItemVm line) =>
        line.IsWeight || !string.IsNullOrEmpty(line.SalePackageId) ? null : QuantityRules.ForUnit(line.Unit);

    private void RaiseCartCommands()
    {
        NotifyLineState();
        (PayCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (DeferCartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (OpenDeferredCartsCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ApplyOrderDiscountCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ReturnPreviousReceiptCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (DeleteReceiptCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ClearCartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (IncreaseQuantityCommand as RelayCommand<CartLineItemVm>)?.RaiseCanExecuteChanged();
        (DecreaseQuantityCommand as RelayCommand<CartLineItemVm>)?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanDeleteActiveReceipt));
        OnPropertyChanged(nameof(IsAtReceiptLimit));
        OnPropertyChanged(nameof(HasHeldReceipts));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task OpenDeferredCartsAsync()
    {
        if (BlockedInTraining())
            return;
        if (_openDeferredCarts is null)
            return;

        await RunOnUiThreadAsync(() => IsMoreActionsVisible = false).ConfigureAwait(false);
        await _openDeferredCarts().ConfigureAwait(true);
        await RunOnUiThreadAsync(() =>
        {
            RefreshFromCart();
            NotifyHeldReceiptsChanged();
            RaiseCartCommands();
        }).ConfigureAwait(false);
    }

    private async Task ApplyOrderDiscountAsync()
    {
        if (_applyOrderDiscount is null)
            return;
        if (!DemandPermission(PosPermissions.ApplyDiscount))
            return;

        await RunOnUiThreadAsync(() => IsMoreActionsVisible = false).ConfigureAwait(false);
        await _applyOrderDiscount().ConfigureAwait(true);
    }

    private async Task AddCustomItemAsync()
    {
        if (_addCustomItem is null)
            return;

        await RunOnUiThreadAsync(() => IsMoreActionsVisible = false).ConfigureAwait(false);
        await _addCustomItem().ConfigureAwait(true);
    }

    /// <summary>Строка «Доп. услуга» в чеке (2026-09-07, как на сайте): без товара, по названию и
    /// сумме. isExpense («Расход») кладёт строку с отрицательной ценой — она вычитается из чека;
    /// «Доход» (доставка, услуга) прибавляется. На сервер строка уходит при оплате
    /// (StagingCartService → PosAddCustomItemAsync).</summary>
    public bool AddCustomItem(string name, double price, double quantity, bool isExpense)
    {
        var title = (name ?? "").Trim();
        if (title.Length == 0 || !double.IsFinite(price) || price <= 0 || !double.IsFinite(quantity) || quantity <= 0)
            return false;

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            _cart.AddCustomItem(title, isExpense ? -price : price, quantity);
            SyncLinesAndTotals();
            // 2026-12-04 (живая проверка «Простой кассы»): добавленная строка объявляется, как у товара, — иначе выделенной оставалась старая и «+», «−», «Удалить» действовали на неё.
            AfterProductAdded(before);
            CartMessage = isExpense
                ? Tr.T("Расход добавлен в чек.", "Чыгаша чекке кошулду.", "Expense added to the receipt.", "Gider fişe eklendi.", "Xarajat chekka qo'shildi.")
                : Tr.T("Услуга добавлена в чек.", "Кызмат чекке кошулду.", "Service added to the receipt.", "Hizmet fişe eklendi.", "Xizmat chekka qo'shildi.");
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART custom item failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить услугу в чек.", "Кызматты чекке кошуу мүмкүн болгон жок.", "Could not add the service to the receipt.", "Hizmet fişe eklenemedi.", "Xizmatni chekka qo'shib bo'lmadi."));
            return false;
        }
    }

    private Task RunOnUiThreadAsync(Action action) =>
        _dispatcher.InvokeAsync(action);
}
