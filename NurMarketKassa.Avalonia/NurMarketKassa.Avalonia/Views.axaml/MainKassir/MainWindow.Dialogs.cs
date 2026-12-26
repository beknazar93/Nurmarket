using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

public partial class MainWindow : ICashierBadgeScanTarget // 2026-11-27 (вечер): скан QR-бейджа на открытой кассе — смена кассира с вопросом
{
    private ICartService? _cartService;
    private IDeferredCartService? _deferredCartService;

    private void WireDialogBridge()
    {
        _hostBridge.AddProductFromCatalog = AddProductFromCatalogAsync;
        _hostBridge.AddWeighedProductWithKnownWeight = AddWeighedProductWithKnownWeightAsync;
        _hostBridge.OpenDeferredCarts = OpenDeferredCartsAsync;
        _hostBridge.OpenNextDeferredCart = OpenNextDeferredCartAsync;
        _hostBridge.ApplyOrderDiscount = ApplyOrderDiscountAsync;
        _hostBridge.AddCustomItem = AddCustomItemAsync;
        _hostBridge.OfferAddUnknownProduct = OfferAddUnknownProductAsync;
        _hostBridge.ReweighCartLine = ReweighCartLineAsync;
        _viewModel.Basket.ChangeVariantLine = ChangeCartLineVariantAsync;
        _viewModel.Basket.AskRemovalReason = AskCartRemovalReasonAsync; // 2026-10-17, этап 4: «Убрать из чека?»
        _hostBridge.ApplyLineDiscount = ApplyLineDiscountAsync;
        _hostBridge.ReplenishStockForProduct = ReplenishStockForProductAsync;
        WireBazaarHooks(); // 2026-11-21 («Базар»): торг по строке и по чеку
        WireCarcassHooks(); // 2026-12-19 («Учёт мяса по тушам»): кнопка «Туша…» в строке чека
    }

    /// <summary>
    /// Базовый остаток кассы с сервера/офлайн-состояния, БЕЗ локальных внесений/изъятий:
    /// 2026-10-27: старый X/Z-отчёт CashShiftService.BuildReportText удалён (Н-16); EffectiveShiftCashBalance прибавляет локальные операции сам.
    /// Для отображения используется EffectiveShiftCashBalance.
    /// </summary>
    internal decimal? GetCurrentBalance() => _shiftCashBalance;

    internal async Task<bool> OpenShiftFromCoordinatorAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await OpenShiftAsync().ConfigureAwait(true);
        return _session.IsShiftOpen;
    }

    internal async Task OpenDeferredCartsAsync()
    {
        var dlg = new DeferredCartsDialog(new DeferredCartsDialogActions
        {
            MergeIntoCurrentAsync = MergeDeferredIntoCurrentAsync,
            OpenAsSeparateAsync = OpenDeferredAsSeparateAsync,
            GetHeldTabs = _viewModel.Basket.GetHeldTabEntries, // 2026-11-21: окно показывает и чеки-вкладки «Отложен ЧЧ:ММ», не только очередь
            IsHeldTab = _viewModel.Basket.IsHeldTab,
        });
        // 2026-10-04: ShowModalAsync — в Windows прежний синхронный показ, на Android — без вложенного цикла.
        await PosDialogHost.ShowModalAsync(dlg, this).ConfigureAwait(true);
        _viewModel.Basket.RefreshFromCart();
    }

    /// <summary>2026-10-17, редизайн (этап 4, макет MCancelled): причина удаления строки из чека.
    /// null — «Оставить» (Esc, ✕): строка остаётся.</summary>
    private async Task<CartRemovalReasonAnswer?> AskCartRemovalReasonAsync(CartRemovalReasonRequest request)
    {
        // 2026-11-05 (функция 12): удаление крупной строки после пробития — PIN старшего (по настройке); отказ = «Оставить», строка остаётся.
        // 2026-12-05: вместо PIN можно отсканировать бейдж старшего (по настройке) — кто это был, уходит в журнал вместе с ответом.
        string? senior = null;
        if (!await ActionGuard.ConfirmAsync(GuardAction.RemovalAfterRing, request.LineTotal, request.Title, name => senior = name).ConfigureAwait(true))
            return null;
        var dlg = new CartRemovalReasonDialog(request);
        if (await PosDialogHost.ShowModalAsync(dlg, this).ConfigureAwait(true) != true || dlg.Answer is not { } answer)
            return null;
        return senior is null ? answer : answer with { SeniorConfirmedBy = CartRemovalLogStore.BadgeConfirmation(senior) };
    }

    /// <summary>2026-10-01: варианты товара (размер/цвет) с сервера. null — сервер недоступен: товар
    /// добавляется как обычно (без варианта), причина — в журнал.
    /// 2026-10-04, владелец: «по одеждам очень тормозит, количество не уменьшается». Был свой кеш на 2 минуты:
    /// каждое первое нажатие ждало сервер до 6 с (без интернета — все 6 с), а после продажи окно ещё до 2 минут
    /// показывало прежний остаток размера. Теперь общий ProductVariantCache: из кеша — сразу, обновление в фоне,
    /// после продажи остаток размера уменьшен сразу, без связи с сервером — не ждём.</summary>
    private Task<List<ProductVariantDto>?> LoadProductVariantsAsync(string productId) =>
        ProductVariantCache.GetAsync(productId, TimeSpan.FromSeconds(4));

    /// <summary>2026-12-26 (аудит кассы, п.8): запреты продажи при добавлении — подтверждения привязаны к текущему чеку.</summary>
    private Task<bool> ConfirmSaleRestrictionsAsync(CatalogProductTileVm vm)
    {
        var cart = ResolveCartService();
        return SaleRestrictionGuard.ConfirmAsync(PosDialogHost.ResolveOwner(this), vm, cart.HasCart ? cart.CartId : null, !cart.HasCart || cart.LineCount == 0);
    }

    /// <summary>2026-12-26 (аудит кассы, п.8): id корзины чека, ушедшего в оплату, — после успеха его подтверждения забываются.</summary>
    private string? _restrictionPaidCartId;

    /// <summary>2026-12-26 (аудит кассы, п.4): перед оплатой — запреты по всем строкам чека (модуль «Касса Плюс»; выключен — сразу true).</summary>
    private async Task<bool> ConfirmSaleRestrictionsBeforePaymentAsync()
    {
        if (TrainingMode.IsActive || !SaleRestrictionFeature.IsAvailable)
            return true;
        var cart = ResolveCartService();
        if (!cart.HasCart)
            return true;
        _restrictionPaidCartId = cart.CartId;
        var lines = cart.Items.Where(i => !string.IsNullOrWhiteSpace(i.ProductId)).Select(i => (i.ProductId!, i.Name)).ToList();
        return await SaleRestrictionGuard.ConfirmBeforePaymentAsync(PosDialogHost.ResolveOwner(this), lines, cart.CartId).ConfigureAwait(true);
    }

    internal async Task AddProductFromCatalogAsync(CatalogProductTileVm vm, string? lineNameOverride = null)
    {
        if (!_session.IsShiftOpen && !TrainingMode.IsActive) // 2026-11-13 (Н-1): в учебном режиме смену не открываем
        {
            await OpenShiftAsync().ConfigureAwait(true);
            if (!_session.IsShiftOpen)
                return;
        }

        // 2026-11-05 (волна 2-А, функция 1): просроченный товар — «Продать всё равно? / Убрать» (или PIN владельца) по настройке; логика в ExpiredSaleGuard.
        if (!TrainingMode.IsActive && !await ExpiredSaleGuard.ConfirmAsync(PosDialogHost.ResolveOwner(this), vm.Id, vm.Title).ConfigureAwait(true))
            return;
        // 2026-12-25 (модуль «Касса Плюс»): запреты продажи — «18+» (одно нажатие «Покупателю есть 18») и «по часам» (обход только по PIN владельца/администратора).
        // 2026-12-26 (аудит кассы, п.8): подтверждения — в пределах этого чека (id корзины); пустой чек — прошлые подтверждения не действуют.
        if (!TrainingMode.IsActive && !await ConfirmSaleRestrictionsAsync(vm).ConfigureAwait(true))
            return;

        // 2026-12-17 (сфера «Аптека»): «Проверьте рецепт» у рецептурного препарата и плашка «срок скоро выйдет»; вне «Аптеки» сервис ничего не делает.
        if (!TrainingMode.IsActive && !await PharmacySaleGuard.ConfirmAsync(PosDialogHost.ResolveOwner(this), vm).ConfigureAwait(true))
            return;

        var cart = ResolveCartService();
        double qtyToAdd;
        decimal? weighAmount = null; // 2026-11-26: «По сумме» в окне «Взвесить» — точная сумма строки (line_total сервера)
        var mustWeigh = ProductUnitNormalizer.RequiresWeighing(vm);

        // 2026-10-06, исследование «Кассы для одежды» (О-01): отсканирован штрихкод размера — этот размер сразу,
        // без окна выбора (количество — из поля количества, обычно 1).
        // 2026-10-06: то же, если штрихкод размера отсканирован в поле поиска каталога и кассир добавил найденный товар.
        var fromSearch = MarketSpheres.IsClothing && VariantBarcodeIndex.Find(_viewModel.Catalog.SearchText?.Trim()) is { } searchHit
                         && string.Equals(searchHit.ProductId, vm.Id, StringComparison.OrdinalIgnoreCase)
            ? searchHit.Variant
            : null;
        if ((_viewModel.Basket.TakeScannedVariant(vm.Id) ?? fromSearch) is { Id: { } scannedVariantId } scanned)
        {
            var scannedQty = ParseManualQuantity(_viewModel.Basket.ManualQuantity, false);
            if (scannedQty <= 0)
                scannedQty = 1;
            if (!scanned.IsActive || (scanned.Quantity < scannedQty && !NegativeStockPolicy.Enabled)) // 2026-11-21: остаток размера не блокирует при «Продавать без остатка»
            {
                var warn = !scanned.IsActive
                    ? Tr.T("Этот размер/цвет снят с продажи. Всё равно добавить?", "Бул өлчөм/түс сатуудан алынган. Баары бир кошулсунбу?",
                        "This size/color is not on sale. Add anyway?", "Bu beden/renk satışta değil. Yine de eklensin mi?", "Bu o'lcham/rang sotuvda emas. Baribir qo'shilsinmi?")
                    : Tr.T($"Остаток этого размера/цвета — {scanned.Quantity:0.###} шт. Всё равно добавить?", $"Бул өлчөм/түстүн калдыгы — {scanned.Quantity:0.###} даана. Баары бир кошулсунбу?",
                        $"Only {scanned.Quantity:0.###} pcs of this size/color left. Add anyway?", $"Bu beden/renkten {scanned.Quantity:0.###} adet kaldı. Yine de eklensin mi?",
                        $"Bu o'lcham/rangdan {scanned.Quantity:0.###} dona qoldi. Baribir qo'shilsinmi?");
                // 2026-10-22 (модалки, пакет 1): глаголы на кнопках вместо «Продолжить» / «Отмена».
                if (!await PosDialogs.ConfirmYesNoModalAsync(this, warn,
                        confirmText: Tr.T("Всё равно добавить", "Баары бир кошуу", "Add anyway", "Yine de ekle", "Baribir qo'shish")))
                    return;
            }
            var scannedParts = new[] { scanned.Size, scanned.Color }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim());
            var scannedLabel = $"{vm.Title} ({string.Join(", ", scannedParts)})";
            _viewModel.Basket.AddVariantFromCatalog(vm, scannedQty, scanned.Price ?? LocalCartService.ParsePrice(vm.PriceLine),
                scannedVariantId, scannedLabel, scanned.Size, scanned.Color);
            return;
        }

        // 2026-10-01, владелец: «магазин одежды — при выборе нужно выбрать размер, цвет, возможно
        // изменение цены, если на какой-то размер или цвет есть скидка». В сфере «Одежда» у товара с
        // вариантами NurCRM (размер/цвет) сначала выбирается вариант; цену и остаток списывает сервер.
        if (MarketSpheres.IsClothing && !mustWeigh && lineNameOverride == null)
        {
            var variants = await LoadProductVariantsAsync(vm.Id).ConfigureAwait(true);
            if (variants is { Count: > 0 } && variants.Any(v => v.IsActive))
            {
                var picker = new VariantPickerWindow(vm, variants);
                await picker.ShowDialog(this).ConfigureAwait(true);
                if (picker.Result is not { Id: { } variantId } chosen)
                    return;
                if (chosen.Quantity < picker.Quantity && !NegativeStockPolicy.Enabled // 2026-11-21: продажа в минус разрешена — не спрашиваем
                    && !await PosDialogs.ConfirmYesNoModalAsync(this, Tr.T(
                        $"Остаток этого размера/цвета — {chosen.Quantity:0.###} шт. Всё равно добавить {picker.Quantity:0} шт.?",
                        $"Бул өлчөм/түстүн калдыгы — {chosen.Quantity:0.###} даана. Баары бир {picker.Quantity:0} даана кошулсунбу?",
                        $"Only {chosen.Quantity:0.###} pcs of this size/color left. Add {picker.Quantity:0} pcs anyway?",
                        $"Bu beden/renkten {chosen.Quantity:0.###} adet kaldı. Yine de {picker.Quantity:0} adet eklensin mi?",
                        $"Bu o'lcham/rangdan {chosen.Quantity:0.###} dona qoldi. Baribir {picker.Quantity:0} dona qo'shilsinmi?"),
                        // 2026-10-22 (модалки, пакет 1): глагол с количеством вместо «Продолжить».
                        confirmText: Tr.T($"Добавить {picker.Quantity:0} шт.", $"{picker.Quantity:0} даана кошуу", $"Add {picker.Quantity:0} pcs",
                            $"{picker.Quantity:0} adet ekle", $"{picker.Quantity:0} dona qo'shish")))
                    return;

                var parts = new[] { chosen.Size, chosen.Color }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim());
                var label = $"{vm.Title} ({string.Join(", ", parts)})";
                var unitPrice = chosen.Price ?? LocalCartService.ParsePrice(vm.PriceLine);
                _viewModel.Basket.AddVariantFromCatalog(vm, picker.Quantity, unitPrice, variantId, label, chosen.Size, chosen.Color);
                return;
            }
        }

        // 2026-11-21 (жалоба магазина по видео: «Кирешки Лайт 33г» в чеке по 0,00, «Оплатить 0,00»): товар без цены в чек молча не кладём — кассиру понятное сообщение,
        // владельцу/администратору — «Указать цену» (карточка товара). Цена появилась — товар добавляется уже с ней.
        if (!TrainingMode.IsActive && ZeroPriceGuard.IsPriceMissing(vm))
        {
            var withPrice = await ResolveMissingPriceAsync(vm).ConfigureAwait(true);
            if (withPrice is null)
                return;
            vm = withPrice;
        }

        // 2026-12-17 (сфера «Аптека», ответ Умара: доля пачки в packages_input копит ошибку округления): у товара есть блистер / упаковка (sale_units, база — таблетка) — на нажатие плитки спрашиваем «чем продать».
        // Скан штрихкода не спрашивает (идёт как таблетка, а штрихкод упаковки продаёт упаковку — прежняя логика). Блистер/упаковка идут тем же путём, что скан упаковки: остаток считается в таблетках (qty × factor).
        if (!mustWeigh && PharmacyProfile.IsActive && !_viewModel.Basket.ScanInProgress
            && PharmacySaleUnits.Choices(vm.Id, vm.Unit, (decimal)LocalCartService.ParsePrice(vm.PriceLine)) is { Count: > 0 } sellChoices)
        {
            var chooser = new SaleUnitChoiceWindow(vm.Title, sellChoices);
            await PosDialogHost.ShowModalAsync(chooser, this).ConfigureAwait(true);
            if (chooser.Result is not { } chosenUnit)
                return;
            if (chosenUnit.Unit is { } saleUnit)
            {
                await _viewModel.Basket.AddScannedSaleUnitAsync(vm, saleUnit).ConfigureAwait(true);
                return;
            }
        }

        if (vm.HasPieceOption && !mustWeigh)
        {
            var pkgDlg = new PackageChoiceDialog(vm.Title, vm.PriceLine, vm.Quantity, vm.PieceOption);
            if (await PosDialogHost.ShowModalAsync(pkgDlg, this).ConfigureAwait(true) != true)
                return;

            if (pkgDlg.IsPieceMode)
            {
                var pieceOption = vm.PieceOption!;
                // Остаток товара в каталоге хранится в единицах ПАЧКИ, поэтому для проверки
                // остатка количество штук нужно перевести в эквивалент пачек. Но в саму
                // корзину должно уйти РЕАЛЬНОЕ число штук по цене за штуку — раньше здесь
                // передавалось количество назад в долях пачки по цене целой пачки (0.2 пачки
                // × 200 сом), что арифметически совпадало с суммой, но давало ту же "цену за
                // единицу", что и целая пачка — из-за этого поштучная и упаковочная продажи
                // сливались в одну строку чека вместо двух отдельных.
                var packageEquivalentQty = pkgDlg.Quantity / pieceOption.QuantityInPackage;
                var reservedElsewhere = _viewModel.Basket.GetQuantityInOtherOpenReceipts(vm.Id);
                if (!StockAvailabilityService.CanAddQuantity(
                        vm.Id, packageEquivalentQty, cart, additionalReserved: reservedElsewhere))
                {
                    if (!await ShowNoStockBlockedAsync(vm.Title, vm.Id, mustWeigh: false, allowOverride: true).ConfigureAwait(true))
                        return;
                    // 2026-12-23 (аудит №4 кассы, п. 1): окно пополнения — в штуках, в акт уходят пачки (штуки ÷ штук в пачке)
                    if (!await TryReplenishStockForOverrideAsync(vm, pkgDlg.Quantity, mustWeigh: false, piecesPerPackage: pieceOption.QuantityInPackage).ConfigureAwait(true))
                        return;
                }

                NoteSellingIntoMinus(vm, packageEquivalentQty, cart, reservedElsewhere);
                _viewModel.Basket.AddProductFromCatalogWithOverride(
                    vm, pkgDlg.Quantity, pieceOption.PieceUnitPrice, pieceOption.Id);
                return;
            }

            qtyToAdd = pkgDlg.Quantity;
        }
        else if (mustWeigh)
        {
            var scale = HardwareModeHelper.UsePhysicalScale()
                ? App.GetRequiredService<ScaleWeightProvider>().Scale
                : null;
            var dlg = new WeighedProductDialog(vm.Title, vm.PriceLine, scale);
            if (await PosDialogHost.ShowModalAsync(dlg, this).ConfigureAwait(true) != true || string.IsNullOrEmpty(dlg.QuantityNormalized))
                return;

            if (!double.TryParse(dlg.QuantityNormalized, NumberStyles.Any, CultureInfo.InvariantCulture, out qtyToAdd) || qtyToAdd <= 0)
                return;
            weighAmount = dlg.AmountTotal;
        }
        else
        {
            // 2026-11-12 (ХМ6, ТЗ хозмаг): товар с дробной единицей («Хозтовары», дробное количество включено) — окно «Количество / длина / площадь»,
            // если кассир сам не набрал количество в поле (по умолчанию «1»). Отмена окна — товар не добавляется. Другие сферы и «шт» — как раньше.
            var manualText = _viewModel.Basket.ManualQuantity?.Trim();
            if (MarketSpheres.Profile.QuantityPad && QuantityRules.ForTile(vm) is { } padRule && string.IsNullOrEmpty(manualText == "1" ? "" : manualText))
            {
                var pad = new QuantityPadDialog(vm.Title, vm.PriceLine, vm.Unit, padRule);
                if (await PosDialogHost.ShowModalAsync(pad, this).ConfigureAwait(true) != true)
                    return;
                qtyToAdd = pad.Quantity;
            }
            else
                qtyToAdd = ParseManualQuantity(_viewModel.Basket.ManualQuantity, false, QuantityRules.ForTile(vm));
            if (qtyToAdd <= 0)
            {
                PosMessageBox.Show(this, Tr.T("Укажите корректное количество.", "Туура санды көрсөтүңүз.", "Enter a valid quantity.", "Geçerli bir miktar girin.", "To'g'ri miqdorni kiriting."), Tr.T("Количество", "Саны", "Quantity", "Miktar", "Miqdor"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        var reservedInOtherOpenReceipts = _viewModel.Basket.GetQuantityInOtherOpenReceipts(vm.Id);
        if (!StockAvailabilityService.CanAddQuantity(
                vm.Id,
                qtyToAdd,
                cart,
                additionalReserved: reservedInOtherOpenReceipts))
        {
            if (!await ShowNoStockBlockedAsync(vm.Title, vm.Id, mustWeigh, allowOverride: true).ConfigureAwait(true))
                return;
            if (!await TryReplenishStockForOverrideAsync(vm, qtyToAdd, mustWeigh).ConfigureAwait(true))
                return;
        }

        // 2026-11-19 (склад К-8): сверх свободного остатка (минус резервы) — по политике склада reserved_sale_policy (warn / block); без признака reservations — молчит.
        if (!TrainingMode.IsActive && !await ReservedSaleGuard.ConfirmAsync(PosDialogHost.ResolveOwner(this), vm, StockAvailabilityService.GetCurrentCartQuantity(vm.Id, cart) + qtyToAdd).ConfigureAwait(true))
            return;

        // AddProductFromCatalog читает ManualQuantity в момент вызова (см. BasketPanelViewModel.AddProductFromCatalog),
        // поэтому сюда обязательно нужно положить реальное добавляемое количество, а не заглушку "1" —
        // иначе взвешенный товар всегда добавится как "1" вместо настоящего веса.
        // Сброс поля к "1" после добавления уже делает сам AddProductFromCatalog
        // (UserPreferences.ResetManualAddQtyAfterAdd, включено по умолчанию), поэтому здесь ничего досбрасывать не нужно.
        // 2026-10-26 (ХМ2): дробная единица «Хозтоваров» (2.5 м) не округляется до целого и в поле количества.
        _viewModel.Basket.ManualQuantity = mustWeigh || QuantityRules.ForTile(vm) != null
            ? MoneyText.Qty(qtyToAdd) // 2026-11-13 (Д-5): количество в чеке — с запятой («1,25»), одна функция показа
            : qtyToAdd.ToString("0", CultureInfo.InvariantCulture);
        // 2026-11-12 (ЭЛ2, сфера «Электроника»): товар из категории «с серийником» — сначала IMEI / серийные номера (по одному на штуку).
        // Отмена окна — товар не добавляется; «Пропустить» — добавляется без номера. В других сферах блок не выполняется.
        List<string>? serials = null;
        if (ElectronicsProfile.IsActive && !mustWeigh && lineNameOverride == null
            && qtyToAdd >= 1 && qtyToAdd % 1 == 0 && ElectronicsProfile.NeedsSerialFor(vm.Id, vm.Category))
        {
            serials = await AskSerialNumbersAsync(vm, (int)qtyToAdd).ConfigureAwait(true);
            if (serials == null)
                return;
        }

        NoteSellingIntoMinus(vm, qtyToAdd, cart, reservedInOtherOpenReceipts);
        var flashBefore = _viewModel.Basket.AddFlashVersion;
        if (weighAmount is { } exactAmount && lineNameOverride == null)
            _viewModel.Basket.AddWeighedByAmount(vm, qtyToAdd, exactAmount);
        else
            _viewModel.Basket.AddProductFromCatalog(vm, lineNameOverride);

        if (serials is { Count: > 0 } && _viewModel.Basket.AddFlashVersion != flashBefore
            && _viewModel.Basket.LastAddedItemId is { } addedLineId
            && ReceiptSnapshotCartEditor.AddLineSerials(cart, addedLineId, serials, ElectronicsProfile.WarrantyMonthsFor(vm.Id, vm.Category))) // 2026-11-13: track_serials / warranty_months с сервера главнее категории
            _viewModel.Basket.RefreshFromCart();
    }

    /// <summary>2026-11-21, владелец: «если товара нет на складе, кассир может продавать в минус». Настройка «Продавать товар без остатка» включена, а остатка не хватает —
    /// мягкая отметка (плашка без окна и вопросов): «остаток будет в минусе»; строка в журнал. Выключена — ничего (товар сюда не доходит: его остановил ShowNoStockBlockedAsync).</summary>
    private void NoteSellingIntoMinus(CatalogProductTileVm vm, double qty, ICartService cart, double additionalReserved)
    {
        if (TrainingMode.IsActive || !NegativeStockPolicy.Enabled || !StockAvailabilityService.WouldGoNegative(vm.Id, qty, cart, additionalReserved: additionalReserved))
            return;
        PosLogger.Log($"CART: «{vm.Title}» ({vm.Id}) добавлен сверх остатка (на складе {StockAvailabilityService.GetWarehouseQuantity(vm.Id):0.###}, в чек {qty:0.###}) — продажа в минус разрешена настройкой.", "CART");
        _prompts.ShowToast(NegativeStockPolicy.OverStockAddedToast(vm.Title)); // 2026-12-25 (аудит кассы №16, п. 4): при PIN на минус — и что при оплате нужен PIN
    }

    /// <summary>2026-11-21: у товара нет цены продажи (<see cref="ZeroPriceGuard"/>). Кассир без права править карточки — сообщение и отказ. Владелец/администратор (или «Склад: редактирование») —
    /// «Указать цену»: свежая карточка с сервера, стандартная форма товара, после сохранения — карточка перечитывается. Возвращает товар с ценой или null (в чек не добавлять).</summary>
    private async Task<CatalogProductTileVm?> ResolveMissingPriceAsync(CatalogProductTileVm vm)
    {
        PosLogger.Log($"CART: у товара «{vm.Title}» ({vm.Id}) нет цены продажи (плитка: «{vm.PriceLine}») — в чек не добавлен без решения кассира.", "CART");
        var catalogApi = App.AppHost?.Services.GetService<ICatalogApiService>();
        if (catalogApi is null || !_permissions.HasPermission(PosPermissions.EditProducts))
        {
            _prompts.ShowWarning(ZeroPriceGuard.CashierText(vm.Title));
            return null;
        }

        if (!await PosDialogs.ConfirmYesNoModalAsync(this, ZeroPriceGuard.OwnerText(vm.Title),
                title: Tr.T("Нет цены", "Баа жок", "No price", "Fiyat yok", "Narx yo'q"), confirmText: ZeroPriceGuard.SetPriceButton).ConfigureAwait(true))
            return null;

        // Свежая карточка (плитка из кэша не хранит часть полей, «Сохранить» стёр бы их на сервере); не ответил сервер — форма из памяти кассы, на сервер уйдут только изменённые поля.
        var toEdit = vm;
        try
        {
            var productId = vm.Id;
            var detail = await ServerAnswerWait.ForegroundAsync("products/detail", t => catalogApi.ProductsDetailAsync(productId, t)).ConfigureAwait(true);
            if (detail is { } json && ProductCatalogMapper.TryTile(json, PosApp.Settings?.ApiBaseUrl ?? "") is { } fresh)
            {
                fresh.ProductImagePath = vm.ProductImagePath;
                toEdit = fresh;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART: карточка {vm.Id} перед указанием цены не прочитана ({ex.GetType().Name}: {ex.Message}) — форма из памяти кассы.", "WARNING");
        }

        var dialog = new ProductEditDialog(catalogApi, toEdit);
        var saved = await dialog.ShowDialog<bool>(this).ConfigureAwait(true);
        if (saved && !dialog.SavePending)
        {
            try
            {
                await ServerAnswerWait.ForegroundAsync("catalog/refresh", t => CatalogCacheService.RefreshProductsAsync([dialog.SavedProductId ?? vm.Id], t)).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"CART: карточка {vm.Id} после указания цены не обновлена в каталоге ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }
        }

        var updated = CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, vm.Id, StringComparison.OrdinalIgnoreCase))
                      ?? ProductCodeLookup.FindExact(vm.Barcode);
        if (updated is null || ZeroPriceGuard.IsPriceMissing(updated))
        {
            _prompts.ShowWarning(ZeroPriceGuard.StillNoPriceText(vm.Title));
            return null;
        }

        return updated;
    }

    /// <summary>2026-11-12 (ЭЛ2): окно серийных номеров. null — кассир отменил (товар не добавляем); пустой список — «Пропустить» (после подтверждения).
    /// Номер, который эта касса уже продавала, — предупреждение «уже продан в чеке №…» (возврат и перепродажа бывают, поэтому не запрет).</summary>
    private async Task<List<string>?> AskSerialNumbersAsync(CatalogProductTileVm vm, int count)
    {
        var inCart = new List<string>();
        var cart = ResolveCartService();
        if (cart.HasCart)
            foreach (var item in CartDisplayHelper.EnumerateItems(cart.Root))
                inCart.AddRange(SerialJournal.ReadSerials(item));

        while (true)
        {
            var dlg = new SerialNumberDialog(vm.Title, count, inCart);
            if (await PosDialogHost.ShowModalAsync(dlg, this).ConfigureAwait(true) != true)
                return null;
            if (dlg.Skipped)
            {
                var skip = await PosDialogs.ConfirmYesNoModalAsync(this,
                    Tr.T("Продать без серийного номера? На чеке и в гарантии его не будет.", "Сериялык номерсиз сатасызбы? Чекте жана кепилдикте ал болбойт.",
                        "Sell without a serial number? It will not appear on the receipt or the warranty.", "Seri numarasız satılsın mı? Fişte ve garantide yer almaz.",
                        "Seriya raqamisiz sotilsinmi? Chekda va kafolatda u bo'lmaydi."),
                    confirmText: Tr.T("Продать без номера", "Номерсиз сатуу", "Sell without number", "Numarasız sat", "Raqamsiz sotish"));
                if (skip)
                    return new List<string>();
                continue;
            }

            var sold = dlg.Serials.Select(s => (Serial: s, Record: SerialJournal.FindSold(s))).FirstOrDefault(x => x.Record != null);
            if (sold.Record is { } prev)
            {
                var again = await PosDialogs.ConfirmYesNoModalAsync(this,
                    Tr.T($"Номер {sold.Serial} уже продан этой кассой ({SerialJournal.Day(prev.SoldAt)}{(prev.ReceiptNo.Length > 0 ? ", чек №" + prev.ReceiptNo : "")}). Продать снова (например, после возврата)?",
                        $"{sold.Serial} номери бул касса аркылуу сатылган ({SerialJournal.Day(prev.SoldAt)}{(prev.ReceiptNo.Length > 0 ? ", чек №" + prev.ReceiptNo : "")}). Кайра сатасызбы (мисалы, кайтаруудан кийин)?",
                        $"Number {sold.Serial} was already sold by this till ({SerialJournal.Day(prev.SoldAt)}{(prev.ReceiptNo.Length > 0 ? ", receipt " + prev.ReceiptNo : "")}). Sell again (e.g. after a return)?",
                        $"{sold.Serial} numarası bu kasada zaten satılmış ({SerialJournal.Day(prev.SoldAt)}{(prev.ReceiptNo.Length > 0 ? ", fiş " + prev.ReceiptNo : "")}). Tekrar satılsın mı (örneğin iadeden sonra)?",
                        $"{sold.Serial} raqami bu kassada allaqachon sotilgan ({SerialJournal.Day(prev.SoldAt)}{(prev.ReceiptNo.Length > 0 ? ", chek №" + prev.ReceiptNo : "")}). Qayta sotilsinmi (masalan, qaytarishdan keyin)?"),
                    confirmText: Tr.T("Продать снова", "Кайра сатуу", "Sell again", "Tekrar sat", "Qayta sotish"));
                if (!again)
                    continue;
            }
            return dlg.Serials.ToList();
        }
    }

    // 2026-10-27: голосовое добавление товара (AddProductByVoiceAsync) убрано вместе с голосовым управлением — есть ИИ-ассистент.
    /// <summary>Штрих-код от весов (Штрих-М и совместимые) уже несёт вес в самом коде —
    /// диалог взвешивания здесь не нужен, вес известен из штрих-кода.</summary>
    internal async Task AddWeighedProductWithKnownWeightAsync(CatalogProductTileVm vm, double weightKg)
    {
        if (!_session.IsShiftOpen && !TrainingMode.IsActive) // 2026-11-13 (Н-1): в учебном режиме смену не открываем
        {
            await OpenShiftAsync().ConfigureAwait(true);
            if (!_session.IsShiftOpen)
                return;
        }

        if (weightKg <= 0)
            return;

        // 2026-11-05 (ревью волн 0–3, В4): весовые этикетки (мясо, сыр, колбаса) — главный случай просрочки; проверка та же, что в AddProductFromCatalogAsync.
        if (!TrainingMode.IsActive && !await ExpiredSaleGuard.ConfirmAsync(PosDialogHost.ResolveOwner(this), vm.Id, vm.Title).ConfigureAwait(true))
            return;
        // 2026-12-25 (модуль «Касса Плюс»): запреты продажи — «18+» (одно нажатие «Покупателю есть 18») и «по часам» (обход только по PIN владельца/администратора).
        if (!TrainingMode.IsActive && !await ConfirmSaleRestrictionsAsync(vm).ConfigureAwait(true))
            return;

        var cart = ResolveCartService();
        var reservedInOtherOpenReceipts = _viewModel.Basket.GetQuantityInOtherOpenReceipts(vm.Id);
        if (!StockAvailabilityService.CanAddQuantity(
                vm.Id, weightKg, cart, additionalReserved: reservedInOtherOpenReceipts))
        {
            if (!await ShowNoStockBlockedAsync(vm.Title, vm.Id, mustWeigh: true, allowOverride: true).ConfigureAwait(true))
                return;
            if (!await TryReplenishStockForOverrideAsync(vm, weightKg, mustWeigh: true).ConfigureAwait(true))
                return;
        }

        NoteSellingIntoMinus(vm, weightKg, cart, reservedInOtherOpenReceipts);
        _viewModel.Basket.ManualQuantity = MoneyText.Qty(weightKg); // 2026-11-13 (Д-5): вес — с запятой
        _viewModel.Basket.AddProductFromCatalog(vm);
    }

    /// <summary>«Доп. услуга» (2026-09-07): произвольная строка чека без товара — доставка,
    /// упаковка, услуга; как на сайте («Интерфейс кассира» → Корзина → «Доп. услуга»). Тип
    /// «Расход» кладёт строку с отрицательной ценой (вычитается из чека), «Доход» — по умолчанию.
    /// 2026-09-21, по просьбе владельца: «Расход», когда в чеке ещё нет ни одного товара — это
    /// не строка продажи (такую всё равно нельзя оплатить, итог уйдёт в минус, см. PayAsync), а
    /// изъятие денег из кассы. Раньше для этого нужно было идти в «История смен → Изъятие» —
    /// теперь та же кнопка «Доп. услуга» сама оформляет изъятие, если корзина пуста.</summary>
    internal async Task AddCustomItemAsync()
    {
        // 2026-10-21 (пакет 6, п. 43): окно само говорит, что «Расход» при пустом чеке — изъятие из кассы.
        var dialog = new CustomServiceDialog { CartIsEmpty = !_viewModel.Basket.HasItems };
        // 2026-10-04: ShowModalAsync — в Windows прежний синхронный показ, на Android — без вложенного цикла.
        if (await PosDialogHost.ShowModalAsync(dialog, this).ConfigureAwait(true) != true)
            return;

        // 2026-10-03: кассир выбрал подсказанный товар каталога — продаём товаром, а не строкой без товара.
        if (dialog.SelectedProduct is { } product)
        {
            await AddProductFromCatalogAsync(product).ConfigureAwait(true);
            return;
        }

        if (dialog.IsExpense && !_viewModel.Basket.HasItems)
        {
            // 2026-12-12 (решение владельца, аудит 12.12): «Расход» при пустом чеке (это то же «Изъятие») бесплатен на всех тарифах — деньги из ящика всегда с записью в смену.
            // 2026-10-04, ТЗ 1.17.48 P0-2: изъятие не больше наличных в кассе и с подтверждением «станет».
            var amount = dialog.AmountMoney; // 2026-12-24 (аудит кассы №11, п. 2): сумма изъятия в decimal
            if (CashWithdrawalGuard.Refusal(amount) is { } refusal)
            {
                _viewModel.Basket.CartMessage = refusal;
                await PosAlertDialog.ShowAsync(this, CashWithdrawalGuard.Title, refusal, PosAlertKind.Warning).ConfigureAwait(true);
                return;
            }
            // 2026-10-22 (модалки, пакет 1): глагол с суммой — «Изъять 500,00 сом» / «Отмена».
            if (!await PosDialogs.ConfirmYesNoModalAsync(this, CashWithdrawalGuard.ConfirmText(amount), CashWithdrawalGuard.Title,
                    confirmText: Tr.T($"Изъять {MoneyText.Som(amount)}", $"{MoneyText.Som(amount)} алуу", $"Withdraw {MoneyText.Som(amount)}",
                        $"{MoneyText.Som(amount)} çek", $"{MoneyText.Som(amount)} olish")).ConfigureAwait(true))
                return;
            RecordCashWithdrawal(dialog.ServiceName, (double)amount);
            return;
        }

        _viewModel.Basket.AddCustomItem(dialog.ServiceName, dialog.Price, dialog.Quantity, dialog.IsExpense);
    }

    private void RecordCashWithdrawal(string reason, double amount)
    {
        if (string.IsNullOrWhiteSpace(NurMarketKassa.PosApp.ActiveShiftId))
        {
            _viewModel.Basket.CartMessage = Tr.T(
                "Изъятие можно оформить только при открытой смене.",
                "Акча алып коюуну ачык смена учурунда гана жасоого болот.",
                "Cash out can only be recorded while a shift is open.",
                "Para çıkışı yalnızca vardiya açıkken yapılabilir.",
                "Chiqimni faqat smena ochiq bo'lganda rasmiylashtirish mumkin.");
            return;
        }

        var op = new CashOperationModel
        {
            Type = "Изъятие",
            Kind = CashOperationKind.Withdrawal,
            Amount = (decimal)amount,
            Cashier = NurMarketKassa.AvaloniaHost.App.CurrentUserId ?? "—",
            Reason = reason,
            Comment = reason,
        };
        RecordCashOperationAsync(op).FireAndForget("касса: внесение/изъятие");
    }

    /// <summary>«Внесение / изъятие» из бокового меню (2026-09-25, по замечанию владельца: окно
    /// «Внесение» было в коде, но на экране его нечем было открыть — оно жило только в «Истории
    /// смен», которой в меню давно нет, а изъять деньги можно было лишь через «Доп. услуга →
    /// Расход» при пустом чеке).</summary>
    internal async Task OpenCashOperationDialogAsync()
    {
        if (!_session.IsShiftOpen || string.IsNullOrWhiteSpace(NurMarketKassa.PosApp.ActiveShiftId))
        {
            _prompts.ShowWarning(Tr.T(
                "Внесение и изъятие можно оформить только при открытой смене.",
                "Акча салууну жана алып коюуну ачык смена учурунда гана жасоого болот.",
                "Cash in and cash out can only be recorded while a shift is open.",
                "Para girişi ve çıkışı yalnızca vardiya açıkken yapılabilir.",
                "Kirim va chiqimni faqat smena ochiq bo'lganda rasmiylashtirish mumkin."));
            return;
        }

        // 2026-12-12 (решение владельца, аудит 12.12): «Внесение / изъятие» бесплатно на всех тарифах — учёт денег смены не продаётся (иначе «должно быть в ящике» не сходится).
        var dialog = new NewOperationDialog(isDeposit: true);
        var shown = await PosDialogHost.ShowAsync(dialog, this).ConfigureAwait(true);
        // 2026-12-25 (модуль «Касса Плюс»): из окна внесения выбран перевод денег или история переводов.
        if (dialog.TransferRequested != NewOperationDialog.CashTransferRequestKind.None)
        {
            await Task.Yield();
            await OpenCashTransferAsync(dialog.TransferRequested == NewOperationDialog.CashTransferRequestKind.History).ConfigureAwait(true);
            return;
        }
        if (shown != true || dialog.ResultOperation is not { } op)
            return;

        // 2026-11-27 (живой проход 27.11, Диктор): продолжение после закрытия окна выполнялось прямо внутри нажатия его кнопки (UIA Invoke) — запись, печать
        // и сообщения держали вызов диктора. Сначала отпускаем нажатие, запись — следующим проходом цикла.
        await Task.Yield();
        await RecordCashOperationAsync(op).ConfigureAwait(true);
    }

    /// <summary>2026-12-25 (модуль «Касса Плюс», признак finance_transfers): «Перевод денег» (кассир — из своей смены в сейф) или «История переводов» (владелец/админ).
    /// Деньги считает сервер: после перевода — свежий остаток смены с сервера, в журнал смены касса ничего не дописывает.</summary>
    private async Task OpenCashTransferAsync(bool history)
    {
        if (history)
        {
            await PosDialogHost.ShowModalAsync(new CashTransfersWindow(), this).ConfigureAwait(true);
            RefreshShiftBalanceQuietAsync().FireAndForget("смена: обновление баланса после переводов");
            return;
        }
        if (await CashTransferLauncher.OpenTransferAsync(this, CashTransferContext.Current()).ConfigureAwait(true) is not { } done)
            return;
        RecordTransferInShiftJournal(done.Result, done.Amount, done.Request);
        RefreshShiftBalanceQuietAsync().FireAndForget("смена: обновление баланса после перевода");
        _viewModel.Basket.CartMessage = NurMarketKassa.Services.Finance.CashTransferText.Done(done.Amount, done.Result.Replayed);
    }

    /// <summary>2026-12-26 (аудит кассы, п.7): перевод из ящика этой смены (или в него) раньше не попадал в местный журнал смены — X/Z-отчёт без связи
    /// (запасная формула по ShiftCashOperationsStore) показывал «в ящике должно быть» без него. Теперь — изъятие/внесение с пометкой «перевод» и id перевода,
    /// сразу отмеченное как записанное на сервере (ServerFlowId = id перевода): ShiftCashFlowSync его не отправит, а NetForShift не вычтет второй раз —
    /// сервер уже учёл перевод в expected_cash. Когда данные смены приходят с сервера, отчёты берут его суммы, местная запись в них не добавляется.</summary>
    private void RecordTransferInShiftJournal(NurMarketKassa.Services.Finance.CashTransferResult result, decimal amount, NurMarketKassa.Services.Finance.CashTransferRequest? request)
    {
        try
        {
            var shiftId = PosApp.ActiveShiftId;
            var cashboxId = PosApp.PosCashboxId;
            if (request is null || amount <= 0m || string.IsNullOrWhiteSpace(shiftId) || string.IsNullOrWhiteSpace(cashboxId))
                return;
            static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
            bool? withdrawal = Same(request.FromCashbox, cashboxId) && (request.FromShift is null || Same(request.FromShift, shiftId)) ? true
                : Same(request.ToCashbox, cashboxId) && (request.ToShift is null || Same(request.ToShift, shiftId)) ? false
                : null;
            if (withdrawal is not { } isWithdrawal)
                return;
            var transferId = result.Transfer?.Id;
            var opId = "transfer-" + (string.IsNullOrWhiteSpace(transferId) ? Guid.NewGuid().ToString("N") : transferId);
            if (ShiftCashOperationsStore.LoadAll().Any(o => string.Equals(o.Id, opId, StringComparison.OrdinalIgnoreCase)))
                return; // тот же перевод (повтор по ключу) — уже записан
            var note = Tr.T("Перевод", "Которуу", "Transfer", "Transfer", "O'tkazma")
                       + (string.IsNullOrWhiteSpace(transferId) ? "" : " №" + transferId)
                       + (string.IsNullOrWhiteSpace(request.Comment) ? "" : " — " + request.Comment!.Trim());
            ShiftCashOperationsStore.Append(new CashOperationModel
            {
                Id = opId,
                Type = isWithdrawal ? "Изъятие" : "Внесение", // ключевые слова для ResolveKind — по-русски, как у остальных записей журнала
                Kind = isWithdrawal ? CashOperationKind.Withdrawal : CashOperationKind.Deposit,
                Amount = amount,
                Cashier = PosApp.CurrentUserId ?? "",
                Comment = note,
            });
            // Внесение — с видом «движение ящика смены»: сервер включил его в expected_cash (NetForShift его не прибавит второй раз).
            ShiftCashOperationsStore.MarkSynced(opId, string.IsNullOrWhiteSpace(transferId) ? opId : transferId!, isWithdrawal ? "cash_transfer_out" : ShiftCashOperationsStore.ShiftDrawerInflowKind);
            if (ShiftCashOperationsStore.PendingAll().Any(o => string.Equals(o.Id, opId, StringComparison.OrdinalIgnoreCase)))
            {
                // Отметка не записалась (файл занят) — убираем запись, иначе ShiftCashFlowSync отправил бы перевод на сервер вторым движением.
                ShiftCashOperationsStore.Remove(opId);
                return;
            }
            PosLogger.Log($"Перевод денег: записан в журнал смены как {(isWithdrawal ? "изъятие" : "внесение")} {amount:0.00} (перевод {transferId ?? "без id"}).", "INFO");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Перевод денег: в журнал смены не записан ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Общая запись внесения/изъятия — и из меню, и из «Доп. услуга → Расход»: журнал
    /// смены, расход в отчёте, остаток в шапке, сервер и приходный/расходный чек. Раньше путь
    /// через «Доп. услугу» и путь через «Историю смен» записывали операцию по-разному.</summary>
    private async Task RecordCashOperationAsync(CashOperationModel op)
    {
        var isWithdrawal = CashOperationModel.ResolveKind(op.Type) == CashOperationKind.Withdrawal;
        try { ShiftCashOperationsStore.Append(op); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // 2026-10-30 (приёмка 1.17.65, блокер 3): файл истории занят — не записываем и не затираем
        {
            _prompts.ShowWarning(ShiftCashOperationsStore.BusyText());
            return;
        }

        // 2026-09-23. Изъятие, сделанное отсюда, не попадало в строку «Расход» Z-отчёта: событие
        // смены писал только путь через «Историю смен». Одна и та же операция давала в отчёте
        // разные цифры в зависимости от того, какой кнопкой её сделали.
        // 2026-11-26: внесение тоже пишется в журнал событий смены (своим видом) — аналитика считает по нему, и раньше внесение в ней исчезало.
        ShiftEventsStore.RecordDrawerOperation(
            isWithdrawal,
            PosApp.ActiveShiftId,
            ShiftEventsStore.OperationKey(op.Id),
            (double)op.Amount,
            op.Note);

        UpdateShiftBalanceUi();
        // На сервер — в движения денег смены (ShiftCashFlowSync), затем свежий остаток смены.
        RefreshShiftBalanceQuietAsync().FireAndForget("смена: обновление баланса");

        // Приходный/расходный чек обязателен: по нему деньги в ящике сходятся при пересчёте
        // кассы. Раньше изъятие проходило молча — подтвердить его было нечем.
        // Печать — в фоне: медленный принтер не подвешивает кассу (2026-09-25).
        var cashier = NurMarketKassa.PosApp.CurrentUserDisplayName;
        string? printError;
        try
        {
            // 2026-10-22 (статьи изъятия): основание на чеке — статья и комментарий («Аренда — за октябрь»), по-русски, как весь чек.
            printError = await Task.Run(() => OperationReceiptPrinter.PrintCashOperation(
                isWithdrawal,
                op.Amount,
                op.ReceiptNote,
                cashier)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            printError = ServerOutageMonitor.UserText(ex); // 2026-11-13 (Н-4): на экран — понятный текст, сырой — в журнал
            PosLogger.Log($"Печать чека операции не удалась: {ex.GetType().Name}: {ex.Message}", "WARNING");
        }

        if (printError is not null)
        {
            _viewModel.Basket.CartMessage = printError;
            return;
        }

        _viewModel.Basket.CartMessage = isWithdrawal
            ? Tr.T(
                $"Изъятие оформлено: {MoneyText.Amount(op.Amount)} сом.",
                $"Акча алынды: {MoneyText.Amount(op.Amount)} сом.",
                $"Cash out recorded: {MoneyText.Amount(op.Amount)} som.",
                $"Para çıkışı kaydedildi: {MoneyText.Amount(op.Amount)} som.",
                $"Chiqim rasmiylashtirildi: {MoneyText.Amount(op.Amount)} so'm.")
            : Tr.T(
                $"Внесение оформлено: {MoneyText.Amount(op.Amount)} сом.",
                $"Акча салынды: {MoneyText.Amount(op.Amount)} сом.",
                $"Cash in recorded: {MoneyText.Amount(op.Amount)} som.",
                $"Para girişi kaydedildi: {MoneyText.Amount(op.Amount)} som.",
                $"Kirim rasmiylashtirildi: {MoneyText.Amount(op.Amount)} so'm.");
    }

    /// <summary>Неизвестный штрих-код при сканировании (2026-09-07, по просьбе владельца): вместо
    /// голого «Товар не найден» — предложить «Добавить на склад» (открывается карточка нового
    /// товара с уже подставленным штрих-кодом) или «Пропустить». После сохранения каталог
    /// перечитывается и созданный товар сразу кладётся в чек тем же путём, что и при обычном
    /// сканировании (с диалогом «пачка/поштучно», если он настроен).</summary>
    internal async Task OfferAddUnknownProductAsync(string barcode)
    {
        var code = (barcode ?? "").Trim();
        // 2026-11-05 (аудит №3, Д3-12): набрано слово, а не штрих-код (пробел или русские буквы) — Enter не предлагает «создать товар», а оставляет текст в поиске по названию.
        if (code.Any(ch => char.IsWhiteSpace(ch) || ch is >= 'Ѐ' and <= 'ӿ'))
        {
            _viewModel.Catalog.SearchText = code;
            _viewModel.Basket.CartMessage = Tr.T($"«{code}» — это не штрих-код, ищем по названию. Если товара нет в списке, проверьте написание.",
                $"«{code}» — штрих-код эмес, аталышы боюнча издеп жатабыз. Тизмеде жок болсо, жазылышын текшериңиз.",
                $"“{code}” is not a barcode, searching by name. If the product is not in the list, check the spelling.",
                $"“{code}” bir barkod değil, ada göre arıyoruz. Ürün listede yoksa yazımı kontrol edin.",
                $"«{code}» shtrix-kod emas, nomi bo'yicha qidiramiz. Ro'yxatda bo'lmasa, yozilishini tekshiring.");
            return;
        }
        // 2026-11-06: этикетка весов «Штрих РС-200» с нулевым значением — не «неизвестный штрих-код», а «в этикетке нет суммы»: цены в весы не загружены.
        // Предлагать создание товара с кодом 2000… здесь бессмысленно.
        if (NurMarketKassa.Core.Application.WeightBarcodeParser.IsCustomLabelWithZeroValue(code, out var zeroCode, out var zeroKind))
        {
            var codeText = zeroCode.TrimStart('0');
            _prompts.ShowWarning(zeroKind == NurMarketKassa.Core.Domain.WeightBarcodeValueKind.Amount
                ? Tr.T($"В этикетке нет суммы (товар с кодом {codeText}): в весы не загружены цены. Загрузите цены в весы («Отправить в весы») или выберите формат «Код-Вес» на весах и в Настройки → Весы → «Штрих-код этикеток».",
                       $"Этикеткада сумма жок ({codeText} коддуу товар): баалар таразага жүктөлгөн эмес. Баасын таразага жүктөңүз («Таразага жөнөтүү») же таразада жана Жөндөөлөр → Таразалар → «Этикетка штрих-коду» ичинде «Код-Салмак» форматын тандаңыз.",
                       $"The label has no amount (item code {codeText}): prices are not loaded into the scale. Load the prices into the scale (“Send to scale”) or choose the “Code-Weight” format on the scale and in Settings → Scales → “Label barcode”.",
                       $"Etikette tutar yok (ürün kodu {codeText}): fiyatlar tartıya yüklenmemiş. Fiyatları tartıya yükleyin («Tartıya gönder») veya tartıda ve Ayarlar → Tartılar → «Etiket barkodu» içinde «Kod-Ağırlık» biçimini seçin.",
                       $"Yorliqda summa yo'q ({codeText} kodli mahsulot): narxlar taroziga yuklanmagan. Narxlarni taroziga yuklang («Taroziga yuborish») yoki tarozida va Sozlamalar → Tarozilar → «Yorliq shtrix-kodi» da «Kod-Vazn» formatini tanlang.")
                : Tr.T($"Вес на этикетке равен нулю (товар с кодом {codeText}) — положите товар на весы и напечатайте этикетку заново.",
                       $"Этикеткадагы салмак нөл ({codeText} коддуу товар) — товарды таразага коюп, этикетканы кайра басыңыз.",
                       $"The weight on the label is zero (item code {codeText}) — put the product on the scale and print the label again.",
                       $"Etiketteki ağırlık sıfır (ürün kodu {codeText}) — ürünü tartıya koyup etiketi yeniden yazdırın.",
                       $"Yorliqdagi vazn nol ({codeText} kodli mahsulot) — mahsulotni taroziga qo'yib, yorliqni qayta chop eting."));
            return;
        }
        var notFound = new PosConfirmDialog(
            Tr.T("Товар не найден", "Товар табылган жок", "Product not found", "Ürün bulunamadı", "Mahsulot topilmadi"),
            Tr.T($"Штрих-код {code} не найден в каталоге. Добавить новый товар на склад?",
                 $"{code} штрих-коду каталогдон табылган жок. Кампага жаңы товар кошолубу?", $"Barcode {code} was not found in the catalog. Add a new product to the warehouse?", $"Barkod {code} katalogda bulunamadı. Depoya yeni ürün eklensin mi?", $"{code} shtrix-kodi katalogda topilmadi. Omborga yangi mahsulot qo'shilsinmi?"),
            Tr.T("Добавить на склад", "Кампага кошуу", "Add to warehouse", "Depoya ekle", "Omborga qo'shish"),
            Tr.T("Пропустить", "Өткөрүп жиберүү", "Skip", "Atla", "O'tkazib yuborish"));
        // 2026-10-20, живая проверка: окно открывается посреди сканирования — Enter сканера здесь не жмёт
        // «Добавить на склад», а следующий код закрывает окно и встаёт в очередь чека (PassScannerThrough).
        notFound.PassScannerThrough(_barcodeInputService, next => _viewModel.Basket.EnqueueBarcode(next));
        var confirmed = await PosDialogHost.ShowModalAsync(notFound, this).ConfigureAwait(true) == true;
        if (!confirmed)
            return;

        var catalogApi = App.AppHost?.Services.GetService<ICatalogApiService>();
        if (catalogApi is null)
        {
            _prompts.ShowToast(Tr.T("Добавление товара недоступно в этом режиме.", "Бул режимде товар кошуу жеткиликсиз.", "Adding a product is not available in this mode.", "Bu modda ürün eklenemez.", "Bu rejimda mahsulot qo'shish mavjud emas."));
            return;
        }

        var dialog = new ProductEditDialog(catalogApi, null, quickAddMode: true) { Barcode = code };
        var saved = await dialog.ShowDialog<bool>(this).ConfigureAwait(true);
        if (!saved)
            return;

        // 2026-11-03 (С-07, аудит «зависание при медленном сервере»): обновление каталога после нового товара — не дольше 8 с (раньше чек был занят, пока не придут
        // все страницы, по 55 с каждая). Не успели — товар в чек не кладём (его ещё нет в локальном каталоге), каталог дозагрузится фоном.
        try
        {
            // 2026-11-07 («при каждом изменении товара весь склад загружается заново»): обновляем только новый товар (карточка по id), без полной загрузки каталога.
            await ServerAnswerWait.ForegroundAsync("catalog/refresh", t => CatalogCacheService.RefreshProductsAsync([dialog.SavedProductId], t)).ConfigureAwait(true);
        }
        catch (ServerNotAnsweringException)
        {
            PosLogger.Log("Новый товар сохранён, но каталог не обновился за 8 с — дозагрузка фоном.", "CATALOG");
            CatalogCacheService.RefreshProductsAsync([dialog.SavedProductId]).FireAndForget("приход: обновление товара в кэше");
            _prompts.ShowToast(Tr.T("Товар добавлен на склад. Сервер отвечает медленно — в чек добавьте его чуть позже.",
                "Товар кампага кошулду. Сервер жай жооп берип жатат — чекке бир аздан кийин кошуңуз.",
                "Product added to the warehouse. The server is slow — add it to the receipt a little later.",
                "Ürün depoya eklendi. Sunucu yavaş — fişe biraz sonra ekleyin.",
                "Mahsulot omborga qo'shildi. Server sekin — chekka birozdan keyin qo'shing."), true);
            return;
        }

        await _viewModel.Catalog.RepublishFromLocalAsync().ConfigureAwait(true);

        var created = CatalogCacheService.Products.FirstOrDefault(p =>
            string.Equals(p.Barcode?.Trim(), code, StringComparison.OrdinalIgnoreCase));
        if (created is null)
        {
            _prompts.ShowToast(Tr.T("Товар добавлен на склад.", "Товар кампага кошулду.", "Product added to the warehouse.", "Ürün depoya eklendi.", "Mahsulot omborga qo'shildi."));
            return;
        }

        await AddProductFromCatalogAsync(created).ConfigureAwait(true);
    }

    /// <summary>2026-10-04, ТЗ разработчика NurCRM: скан QR клиента «NURCRM…», а клиента с этим телефоном
    /// в базе нет. Молча не заводим — открываем существующее окно выбора клиента сразу на «Новом клиенте»
    /// с подставленным телефоном; ФИО вводит кассир и жмёт «+ Добавить клиента» (то же добавление, что в
    /// окне оплаты). Возвращает выбранного или добавленного клиента, null — окно закрыли.</summary>
    internal async Task<NurMarketKassa.ViewModels.ClientOption?> OfferNewClientFromQrAsync(string phone)
    {
        var clientsApi = App.AppHost?.Services.GetService<IClientsApiService>();
        if (clientsApi is null)
            return null;

        var picker = new NurMarketKassa.ViewModels.CheckoutViewModel(new CartTotalsCalculator.CartTotals(), "", "", clientsApi)
        {
            NewClientPhone = phone,
        };
        picker.ErrorMessage = Tr.T(
            $"Клиента с номером {phone} нет в базе. Введите имя и нажмите «+ Добавить клиента» — или закройте окно, чтобы продать без клиента.",
            $"{phone} номерлүү кардар базада жок. Атын жазып, «+ Клиентти кошуу» баскычын басыңыз — же кардарсыз сатуу үчүн терезени жабыңыз.",
            $"There is no customer with number {phone}. Enter a name and press “+ Add client” — or close the window to sell without a customer.",
            $"{phone} numaralı müşteri veritabanında yok. Adını girip «+ Müşteri ekle»ye basın — ya da müşterisiz satış için pencereyi kapatın.",
            $"{phone} raqamli mijoz bazada yo'q. Ismini kiriting va «+ Mijoz qo'shish» tugmasini bosing — yoki mijozsiz sotish uchun oynani yoping.");

        await ClientPickerDialog.OpenForNewClient(this, picker).ConfigureAwait(true);
        RestoreScannerFocus();
        return picker.SelectedClient;
    }

    internal async Task ApplyOrderDiscountAsync()
    {
        if (!Authorize(PosPermissions.ApplyDiscount))
            return;
        var dlg = App.GetRequiredService<OrderDiscountDialog>();
        // 2026-10-21 (пакет 6, п. 18): предпросмотр «Было → станет» — от суммы строк после их скидок.
        dlg.SetPreviewBase(_viewModel.Basket.Lines.Sum(l => l.LineTotal));
        // 2026-10-04: ShowModalAsync — в Windows прежний синхронный показ, на Android — без вложенного цикла.
        if (await PosDialogHost.ShowModalAsync(dlg, this).ConfigureAwait(true) != true)
            return;

        if (dlg.ClearRequested)
        {
            if (_viewModel.Basket.ApplyOrderDiscount(null, null, clear: true))
                _viewModel.Basket.CartMessage = Tr.T("Скидка сброшена.", "Арзандатуу алынып салынды.", "Discount cleared.", "İndirim kaldırıldı.", "Chegirma bekor qilindi.");
            return;
        }

        // 2026-11-05 (функции 2 и 12): скидка на чек выше порога — PIN старшего (по настройке); процент считаем от суммы строк.
        var orderBase = (double)_viewModel.Basket.Lines.Sum(l => l.LineTotal);
        var orderPercent = FraudAnalyzer.DiscountPercentOf(dlg.DiscountMode, double.TryParse(dlg.DiscountValue, NumberStyles.Any, CultureInfo.InvariantCulture, out var orderValue) ? orderValue : 0, orderBase);
        if (!await ActionGuard.ConfirmAsync(GuardAction.Discount, orderPercent, Tr.T("на чек", "чекке", "on the receipt", "fişe", "chekka")).ConfigureAwait(true))
            return;

        var (previousPercent, previousTotal) = _viewModel.Basket.ReadOrderDiscount();
        // 2026-10-20 (живой аудит кассы, К5): скидка записывается в чек без обновления экрана — покупатель её не видит,
        // пока кассир не ответит «Я знаю что делаю»; «Отмена» — прежняя скидка, экран не менялся.
        if (_viewModel.Basket.ApplyOrderDiscount(dlg.DiscountMode, dlg.DiscountValue, refresh: false))
        {
            if (!await ConfirmSellingAtLossAsync(_viewModel.Basket.LossWarningTextFromCart()).ConfigureAwait(true))
            {
                _viewModel.Basket.RestoreOrderDiscount(previousPercent, previousTotal, refresh: false);
                _viewModel.Basket.CartMessage = LossDiscountCancelledText();
                return;
            }
            _viewModel.Basket.RefreshFromCart();
            FraudMonitor.OnDiscount(orderPercent, orderBase * orderPercent / 100, Tr.T("на чек", "чекке", "on the receipt", "fişe", "chekka")); // 2026-11-05 (функция 2)
            _viewModel.Basket.CartMessage = dlg.DiscountMode == "percent"
                ? Tr.T($"Скидка {dlg.DiscountValue}% применена.", $"{dlg.DiscountValue}% арзандатуу колдонулду.", $"{dlg.DiscountValue}% discount applied.", $"%{dlg.DiscountValue} indirim uygulandı.", $"{dlg.DiscountValue}% chegirma qo'llandi.")
                : Tr.T($"Скидка {dlg.DiscountValue} сом применена.", $"{dlg.DiscountValue} сом арзандатуу колдонулду.", $"{dlg.DiscountValue} som discount applied.", $"{dlg.DiscountValue} som indirim uygulandı.", $"{dlg.DiscountValue} so'm chegirma qo'llandi.");
        }
    }

    /// <summary>2026-10-06, исследование «Кассы для одежды» (О-03): «Размер» на строке чека — то же окно выбора размера
    /// и цвета, что при добавлении товара; выбранный вариант заменяет строку с тем же количеством.</summary>
    internal async Task ChangeCartLineVariantAsync(CartLineItemVm line)
    {
        if (string.IsNullOrWhiteSpace(line.ProductId) || string.IsNullOrWhiteSpace(line.ItemId))
            return;
        var vm = CatalogCacheService.Products.ToList().FirstOrDefault(p => string.Equals(p.Id, line.ProductId, StringComparison.OrdinalIgnoreCase));
        if (vm is null)
            return;
        var variants = await LoadProductVariantsAsync(vm.Id).ConfigureAwait(true);
        if (variants is not { Count: > 0 } || !variants.Any(v => v.IsActive))
        {
            PosMessageBox.Show(this, Tr.T("Размеры этого товара не загрузились — проверьте связь и попробуйте ещё раз.", "Бул товардын өлчөмдөрү жүктөлгөн жок — байланышты текшерип, кайра аракет кылыңыз.",
                    "The sizes of this product did not load — check the connection and try again.", "Bu ürünün bedenleri yüklenemedi — bağlantıyı kontrol edip tekrar deneyin.",
                    "Bu mahsulotning o'lchamlari yuklanmadi — aloqani tekshirib, qayta urinib ko'ring."),
                line.ChangeVariantTooltip, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var picker = new VariantPickerWindow(vm, variants, Tr.T("Заменить", "Алмаштыруу", "Replace", "Değiştir", "Almashtirish"));
        await picker.ShowDialog(this).ConfigureAwait(true);
        if (picker.Result is not { Id: { } variantId } chosen || string.Equals(variantId, line.VariantId, StringComparison.OrdinalIgnoreCase))
            return;
        var qty = line.Quantity > 0 ? line.Quantity : 1;
        if (chosen.Quantity < qty
            && !await PosDialogs.ConfirmYesNoModalAsync(this, Tr.T(
                $"Остаток этого размера/цвета — {chosen.Quantity:0.###} шт. Всё равно заменить?",
                $"Бул өлчөм/түстүн калдыгы — {chosen.Quantity:0.###} даана. Баары бир алмаштырылсынбы?",
                $"Only {chosen.Quantity:0.###} pcs of this size/color left. Replace anyway?",
                $"Bu beden/renkten {chosen.Quantity:0.###} adet kaldı. Yine de değiştirilsin mi?",
                $"Bu o'lcham/rangdan {chosen.Quantity:0.###} dona qoldi. Baribir almashtirilsinmi?"),
                // 2026-10-22 (модалки, пакет 1): глагол вместо «Продолжить».
                confirmText: Tr.T("Всё равно заменить", "Баары бир алмаштыруу", "Replace anyway", "Yine de değiştir", "Baribir almashtirish")))
            return;
        var parts = new[] { chosen.Size, chosen.Color }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim());
        _viewModel.Basket.ReplaceLineVariant(line, vm, chosen.Price ?? LocalCartService.ParsePrice(vm.PriceLine), variantId,
            $"{vm.Title} ({string.Join(", ", parts)})", chosen.Size, chosen.Color);
    }

    internal async Task ReweighCartLineAsync(CartLineItemVm line)
    {
        if (!Authorize(PosPermissions.ViewScales))
            return;
        if (!line.IsWeight || string.IsNullOrWhiteSpace(line.ItemId))
            return;

        var scale = HardwareModeHelper.UsePhysicalScale()
            ? App.GetRequiredService<ScaleWeightProvider>().Scale
            : null;
        var dialog = new WeighedProductDialog(
            line.Title,
            Tr.T($"{MoneyText.Amount(line.UnitPrice)} сом", $"{MoneyText.Amount(line.UnitPrice)} сом", $"{MoneyText.Amount(line.UnitPrice)} som", $"{MoneyText.Amount(line.UnitPrice)} som", $"{MoneyText.Amount(line.UnitPrice)} so'm"),
            scale,
            line.Quantity.ToString("0.###", CultureInfo.InvariantCulture),
            Tr.T("Обновить", "Жаңылоо", "Update", "Güncelle", "Yangilash"));

        if (await PosDialogHost.ShowModalAsync(dialog, this).ConfigureAwait(true) != true ||
            !double.TryParse(dialog.QuantityNormalized, NumberStyles.Any, CultureInfo.InvariantCulture, out var quantity) ||
            quantity <= 0)
            return;

        // 2026-11-26: «По сумме» — строка получает точную сумму (line_total сервера); нельзя (нет признака, скидка в строке) — вес × цена, как раньше.
        if (dialog.AmountTotal is not { } reweighAmount || !ReceiptSnapshotCartEditor.SetLineWeighedAmount(ResolveCartService(), line.ItemId, quantity, reweighAmount))
            ResolveCartService().UpdateQuantity(line.ItemId, quantity);
        _viewModel.Basket.RefreshFromCart();
        _viewModel.Basket.CartMessage = Tr.T($"Вес «{line.Title}» обновлён: {quantity:0.###} кг.", $"«{line.Title}» салмагы жаңыртылды: {quantity:0.###} кг.", $"Weight of “{line.Title}” updated: {quantity:0.###} kg.", $"«{line.Title}» ağırlığı güncellendi: {quantity:0.###} kg.", $"«{line.Title}» og'irligi yangilandi: {quantity:0.###} kg.");
    }

    internal async Task ApplyLineDiscountAsync(CartLineItemVm line)
    {
        // 2026-12-03 (правка цены по праву): без права на скидку, но с разрешённой правкой цены — сразу окно цены.
        var offerPrice = CanOfferLinePrice(line);
        if (offerPrice && !_permissions.HasPermission(PosPermissions.ApplyDiscount))
        {
            await ChangeLinePriceAsync(line).ConfigureAwait(true);
            return;
        }
        if (!Authorize(PosPermissions.ApplyDiscount))
            return;
        if (string.IsNullOrWhiteSpace(line.ItemId))
            return;

        var cart = ResolveCartService();
        var (mode, value) = ReadLineDiscount(cart, line.ItemId);
        var dialog = App.GetRequiredService<OrderDiscountDialog>();
        dialog.SetItemMode(line.Title, mode, value);
        // 2026-10-21 (пакет 6, п. 18): предпросмотр «Было → станет» — от цены × количество строки.
        dialog.SetPreviewBase(line.UnitPrice * line.Quantity);
        if (offerPrice)
            dialog.OfferPriceChange();
        if (await PosDialogHost.ShowModalAsync(dialog, this).ConfigureAwait(true) != true)
            return;
        if (dialog.PriceRequested)
        {
            await ChangeLinePriceAsync(line).ConfigureAwait(true);
            return;
        }

        // 2026-11-05 (функции 2 и 12): скидка на позицию выше порога — PIN старшего (по настройке).
        var linePercent = dialog.ClearRequested ? 0 : FraudAnalyzer.DiscountPercentOf(dialog.DiscountMode,
            double.TryParse(dialog.DiscountValue, NumberStyles.Any, CultureInfo.InvariantCulture, out var lineValue) ? lineValue : 0, line.UnitPrice * line.Quantity);
        if (!await ActionGuard.ConfirmAsync(GuardAction.Discount, linePercent, line.Title).ConfigureAwait(true))
            return;

        // 2026-09-08: "Максимальная скидка" — реальная серверная настройка (app.nurcrm.kg,
        // Моя компания → Касса), владелец попросил применять её и к скидке на позицию, а не
        // только на весь чек (см. тот же лимит в BasketPanelViewModel.ApplyOrderDiscount).
        // Владелец/админ (ViewSettings) не ограничены, как и на сайте.
        if (!dialog.ClearRequested
            && string.Equals(dialog.DiscountMode, "percent", StringComparison.OrdinalIgnoreCase)
            && MaxDiscountGate.Limit is { } lineLimitPercent
            && !(App.AppHost?.Services.GetService<IPermissionService>()?.HasPermission(PosPermissions.ViewSettings) ?? true)
            && decimal.TryParse(dialog.DiscountValue, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var enteredLineValue)
            && enteredLineValue > lineLimitPercent)
        {
            _prompts.ShowWarning(Tr.T(
                $"Скидка не может превышать {lineLimitPercent:0.##}% — таково ограничение для сотрудников.",
                $"Арзандатуу {lineLimitPercent:0.##}%дан ашпашы керек — бул кызматкерлер үчүн чектөө.",
                $"The discount can't exceed {lineLimitPercent:0.##}% — that's the limit set for employees.",
                $"İndirim en fazla %{lineLimitPercent:0.##} olabilir — personel için belirlenen sınır budur.",
                $"Chegirma {lineLimitPercent:0.##}%dan oshmasligi kerak — bu xodimlar uchun belgilangan chegara."));
            return;
        }

        // Тот же лимит для скидки, введённой СУММОЙ: диалог позволяет переключить режим, и без
        // этой проверки ограничение обходилось одним переключателем (см. BasketPanelViewModel).
        if (!dialog.ClearRequested
            && !string.Equals(dialog.DiscountMode, "percent", StringComparison.OrdinalIgnoreCase)
            && MaxDiscountGate.Limit is { } lineLimitForSum
            && !(App.AppHost?.Services.GetService<IPermissionService>()?.HasPermission(PosPermissions.ViewSettings) ?? true)
            && decimal.TryParse(dialog.DiscountValue, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var enteredLineSum))
        {
            var lineGross = (decimal)(line.UnitPrice * line.Quantity);
            if (lineGross > 0m)
            {
                var effectivePercent = enteredLineSum / lineGross * 100m;
                if (effectivePercent > lineLimitForSum)
                {
                    var allowedSum = lineGross * lineLimitForSum / 100m;
                    _prompts.ShowWarning(Tr.T(
                        $"Скидка не может превышать {lineLimitForSum:0.##}% — это {MoneyText.Amount(allowedSum)} сом для этой позиции.",
                        $"Арзандатуу {lineLimitForSum:0.##}%дан ашпашы керек — бул позиция үчүн {MoneyText.Amount(allowedSum)} сом.",
                        $"The discount can't exceed {lineLimitForSum:0.##}% — that is {MoneyText.Amount(allowedSum)} som for this line.",
                        $"İndirim en fazla %{lineLimitForSum:0.##} olabilir — bu satır için {MoneyText.Amount(allowedSum)} som.",
                        $"Chegirma {lineLimitForSum:0.##}%dan oshmasligi kerak — bu qator uchun {MoneyText.Amount(allowedSum)} so'm."));
                    return;
                }
            }
        }

        ReceiptSnapshotCartEditor.PatchLineDiscount(
            cart,
            line.ItemId,
            dialog.ClearRequested ? null : dialog.DiscountMode,
            dialog.ClearRequested ? null : dialog.DiscountValue);
        // 2026-10-04: скидка увела товар ниже закупки — без «Я знаю что делаю» возвращаем прежнюю скидку.
        // 2026-10-20 (живой аудит кассы, К5): вопрос — до обновления экрана: пока окно «Продажа в убыток» открыто,
        // ни кассир, ни покупатель (экран покупателя) скидку не видят; «Отмена» — прежняя скидка без мигания.
        if (!dialog.ClearRequested && !await ConfirmSellingAtLossAsync(_viewModel.Basket.LossWarningTextFromCart()).ConfigureAwait(true))
        {
            ReceiptSnapshotCartEditor.PatchLineDiscount(
                cart,
                line.ItemId,
                mode,
                value?.ToString(CultureInfo.InvariantCulture));
            _viewModel.Basket.CartMessage = LossDiscountCancelledText();
            return;
        }
        _viewModel.Basket.RefreshFromCart();
        if (!dialog.ClearRequested)
            FraudMonitor.OnDiscount(linePercent, line.UnitPrice * line.Quantity * linePercent / 100, line.Title); // 2026-11-05 (функция 2)
        _viewModel.Basket.CartMessage = dialog.ClearRequested
            ? Tr.T($"Скидка на «{line.Title}» удалена.", $"«{line.Title}» үчүн арзандатуу алынып салынды.", $"Discount on “{line.Title}” removed.", $"«{line.Title}» için indirim kaldırıldı.", $"«{line.Title}» uchun chegirma olib tashlandi.")
            : Tr.T($"Скидка на «{line.Title}» применена.", $"«{line.Title}» үчүн арзандатуу колдонулду.", $"Discount on “{line.Title}” applied.", $"«{line.Title}» için indirim uygulandı.", $"«{line.Title}» uchun chegirma qo'llandi.");
    }

    /// <summary>2026-10-04, клиент: «если скидку случайно выдать в убыток — предупреждающий экран, и после
    /// подтверждения добавить скидку (кнопка «Я знаю что делаю»)». true — убытка нет или кассир подтвердил.</summary>
    /// <param name="lossText">2026-10-20 (К5): текст убытка, посчитанный по чеку ДО обновления экрана (LossWarningTextFromCart);
    /// null — убытка нет.</param>
    private async Task<bool> ConfirmSellingAtLossAsync(string? lossText)
    {
        if (lossText is not { } text)
            return true;
        // 2026-11-13 (сервер bc1112): без права «Продажа ниже закупки» (can_sell_below_cost) «Я знаю что делаю» не предлагаем — сервер такую продажу не проведёт.
        // Скидка не применяется (вызывающий код возвращает прежнюю), кассиру — что нужно сделать. Список строк берём из текста убытка.
        if (!_viewModel.Basket.CanSellBelowCost)
            await BelowCostGuard.RecheckProfileAsync().ConfigureAwait(true); // 2026-11-13: право могли выдать на сайте при открытом чеке — перечитываем профиль до отказа
        if (!_viewModel.Basket.CanSellBelowCost)
        {
            PosLogger.Log("Скидка в убыток не применена: права can_sell_below_cost нет.", "CART");
            _prompts.ShowWarning(BelowCostGuard.BlockedText(Array.Empty<BelowCostHit>()) + "\n\n" + text);
            return false;
        }
        // 2026-10-04: ShowModalAsync — в Windows прежний синхронный показ, на Android — без вложенного цикла.
        var ok = await PosConfirmDialog.ShowModalAsync(
            this,
            Tr.T("Продажа в убыток", "Зыянга сатуу", "Selling at a loss", "Zararına satış", "Zarariga sotish"),
            text + "\n\n" + Tr.T("Применить скидку?", "Арзандатууну колдоносузбу?", "Apply the discount?", "İndirim uygulansın mı?", "Chegirma qo'llansinmi?"),
            Tr.T("Я знаю что делаю", "Эмне кылып жатканымды билем", "I know what I'm doing", "Ne yaptığımı biliyorum", "Nima qilayotganimni bilaman"),
            Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
            PosConfirmAccent.Danger).ConfigureAwait(true);
        PosLogger.Log(ok ? "Скидка в убыток подтверждена кассиром («Я знаю что делаю»)." : "Скидка в убыток отменена кассиром.", "CART");
        return ok;
    }

    private static string LossDiscountCancelledText() => Tr.T(
        "Скидка не применена: товар ушёл бы в убыток.",
        "Арзандатуу колдонулган жок: товар зыянга сатылмак.",
        "Discount not applied: the item would sell at a loss.",
        "İndirim uygulanmadı: ürün zararına satılacaktı.",
        "Chegirma qo'llanmadi: mahsulot zarariga sotilardi.");

    private static (string? Mode, decimal? Value) ReadLineDiscount(ICartService cart, string itemId)
    {
        foreach (var item in CartDisplayHelper.EnumerateItems(cart.Root))
        {
            if (!string.Equals(CartDisplayHelper.TryItemId(item), itemId, StringComparison.Ordinal))
                continue;

            if (item.TryGetProperty("discount_percent", out var percent) &&
                JsonNumericReader.TryToDouble(percent, out var percentValue))
                return ("percent", (decimal)percentValue);
            if (item.TryGetProperty("discount_total", out var total) &&
                JsonNumericReader.TryToDouble(total, out var totalValue))
                return ("sum", (decimal)totalValue);
            break;
        }

        return (null, null);
    }

    private async Task<bool> MergeDeferredIntoCurrentAsync(IReadOnlyList<DeferredCartEntry> entries)
    {
        if (entries.Count == 0)
            return false;

        if (!_session.IsShiftOpen && !TrainingMode.IsActive) // 2026-11-13 (Н-1): в учебном режиме смену не открываем
        {
            await OpenShiftAsync().ConfigureAwait(true);
            if (!_session.IsShiftOpen)
                return false;
        }

        foreach (var entry in entries)
        {
            if (!await AddDeferredEntryItemsToActiveCartAsync(entry, applyOrderDiscount: true).ConfigureAwait(true))
                return false;

            DeferredCartsStore.RemoveIds(new[] { entry.Id });
            _viewModel.Basket.RemoveHeldTab(entry.Id); // 2026-11-21: чек был вкладкой — позиции перенесены, вкладка закрывается
        }

        _viewModel.Basket.RefreshFromCart();
        _viewModel.Basket.CartMessage = Tr.T($"Позиции из {entries.Count} отложенных чеков добавлены в текущий чек.", $"{entries.Count} калтырылган чектин позициялары учурдагы чекке кошулду.", $"Items from {entries.Count} held receipt(s) added to the current receipt.", $"{entries.Count} bekletilen fişin kalemleri mevcut fişe eklendi.", $"{entries.Count} ta kechiktirilgan chekdagi pozitsiyalar joriy chekka qo'shildi.");
        return true;
    }

    private async Task<bool> OpenDeferredAsSeparateAsync(DeferredCartEntry entry)
    {
        // 2026-11-21: чек-вкладка «Отложен ЧЧ:ММ» — просто переключаемся на вкладку (корзина и серверная часть уже у неё).
        if (_viewModel.Basket.OpenHeldTab(entry.Id))
            return true;

        if (!_session.IsShiftOpen && !TrainingMode.IsActive) // 2026-11-13 (Н-1): в учебном режиме смену не открываем
        {
            await OpenShiftAsync().ConfigureAwait(true);
            if (!_session.IsShiftOpen)
                return false;
        }

        if (!await ValidateDeferredEntryStockAsync(entry).ConfigureAwait(true))
            return false;

        var cart = ResolveCartService();
        if (cart.HasCart && cart.LineCount > 0)
        {
            var deferResult = await ResolveDeferredCartService()
                .DeferCurrentCartAsync(startNewSale: false)
                .ConfigureAwait(true);
            if (!deferResult.IsSuccess)
            {
                PosMessageBox.Show(this, deferResult.ErrorMessage ?? Tr.T("Не удалось сохранить текущий чек.", "Учурдагы чекти сактоо мүмкүн болгон жок.", "Could not save the current receipt.", "Mevcut fiş kaydedilemedi.", "Joriy chekni saqlab bo'lmadi."),
                    Tr.T("Отложенные", "Калтырылган себеттер", "Held carts", "Bekleyen sepetler", "Kechiktirilgan savatlar"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        StagingCartService.StartEmpty(cart);
        OpenReceiptSnapshot.ApplyDeferredStaging(cart, entry.CartJson);
        DeferredCartsStore.RemoveIds(new[] { entry.Id });
        _viewModel.Basket.RefreshFromCart();
        _viewModel.Basket.CartMessage = Tr.T($"Открыт отложенный чек «{entry.Label}».", $"Калтырылган «{entry.Label}» чеги ачылды.", $"Opened held receipt “{entry.Label}”.", $"Bekletilen fiş açıldı: «{entry.Label}».", $"Kechiktirilgan chek ochildi: «{entry.Label}».");
        return true;
    }

    /// <summary>
    /// Вызывается сразу после успешной оплаты (см. AvaloniaPosCheckoutUiFlow.OpenNextDeferredCartIfAnyAsync).
    /// Если у кассира есть другие отложенные чеки (например, очередь ожидающих клиентов),
    /// автоматически открывает самый старый вместо пустого нового чека.
    /// </summary>
    private async Task OpenNextDeferredCartAsync()
    {
        // 2026-12-03: при включённой настройке «Отложенный чек остаётся отложенным» очередь сама не открывается (null).
        var oldest = NurMarketKassa.ViewModels.Main.BasketPanelViewModel.NextDeferredAfterSale();
        if (oldest == null)
        {
            // Отложенных чеков нет — можно спокойно свернуть уже отработавшую доп. вкладку
            // ("Чек 2"/"Чек 3") обратно на "Негизги чек". Делаем это здесь, а не сразу после
            // оплаты, чтобы не конфликтовать с восстановлением отложенного чека выше.
            _viewModel.Basket.ReturnToPrimaryReceiptIfSecondary();
            return;
        }

        await OpenDeferredAsSeparateAsync(oldest).ConfigureAwait(true);
    }

    private async Task<bool> AddDeferredEntryItemsToActiveCartAsync(
        DeferredCartEntry entry,
        bool applyOrderDiscount = false)
    {
        if (!await ValidateDeferredEntryStockAsync(entry).ConfigureAwait(true))
            return false;

        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(entry.CartJson) ? "{}" : entry.CartJson);
        var root = doc.RootElement;
        var lines = CartDisplayHelper.EnumerateItems(root).ToList();
        if (lines.Count == 0)
            return true;

        var cart = ResolveCartService();
        if (!cart.HasCart)
            StagingCartService.StartEmpty(cart);

        foreach (var line in lines)
        {
            var productId = CartDisplayHelper.TryProductId(line);
            if (string.IsNullOrEmpty(productId))
                continue;

            var qty = CartDisplayHelper.LineQuantity(line);
            if (qty <= 0)
                continue;

            var product = ResolveCatalogProductForCartLine(line, productId);
            if (product == null)
                continue;

            // 2026-09-29: строка варианта (доп. штрихкод) остаётся своей строкой со своим
            // названием, а не сливается в основной товар (см. ReceiptSnapshotCartEditor.AddProduct).
            var variantName = line.TryGetProperty(ReceiptSnapshotCartEditor.VariantNameField, out var variantEl)
                              && variantEl.ValueKind == JsonValueKind.String
                ? variantEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(variantName))
                cart.AddItem(product, qty);
            else
                cart.AddItem(product, qty, variantName);
            ApplyDeferredLineDiscount(cart, line, productId);
        }

        if (applyOrderDiscount)
            ApplyDeferredOrderDiscount(cart, root);

        await Task.CompletedTask.ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Переносит построчную скидку из снимка отложенного чека на соответствующую строку
    /// текущего чека. Скидка переводится в сумму и накапливается, чтобы слияние нескольких
    /// отложенных чеков с одним товаром не затирало ранее перенесённую скидку.
    /// </summary>
    private static void ApplyDeferredLineDiscount(ICartService cart, JsonElement snapshotLine, string productId)
    {
        var deferredDiscount = DeferredLineDiscountAmount(snapshotLine);
        if (deferredDiscount <= 1e-6)
            return;

        foreach (var item in CartDisplayHelper.EnumerateItems(cart.Root))
        {
            if (!string.Equals(CartDisplayHelper.TryProductId(item), productId, StringComparison.OrdinalIgnoreCase))
                continue;

            var itemId = CartDisplayHelper.TryItemId(item);
            if (string.IsNullOrEmpty(itemId))
                return;

            var total = DeferredLineDiscountAmount(item) + deferredDiscount;
            ReceiptSnapshotCartEditor.PatchLineDiscount(
                cart,
                itemId,
                "sum",
                total.ToString("0.##", CultureInfo.InvariantCulture));
            return;
        }
    }

    private static double DeferredLineDiscountAmount(JsonElement line)
    {
        foreach (var key in new[] { "discount_total", "line_discount", "discount" })
        {
            if (line.TryGetProperty(key, out var v) && JsonNumericReader.TryToDouble(v, out var d) && d > 0)
                return d;
        }

        if (line.TryGetProperty("discount_percent", out var p)
            && JsonNumericReader.TryToDouble(p, out var pct) && pct > 0)
        {
            var gross = CartDisplayHelper.LineQuantity(line) * CartDisplayHelper.UnitPrice(line);
            return gross * Math.Min(pct, 100) / 100.0;
        }

        return 0;
    }

    private async Task<bool> ValidateDeferredEntryStockAsync(DeferredCartEntry entry)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(entry.CartJson) ? "{}" : entry.CartJson);
        var requestedProducts = CartDisplayHelper.EnumerateItems(doc.RootElement)
            .Select(line => new
            {
                ProductId = CartDisplayHelper.TryProductId(line),
                Quantity = CartDisplayHelper.LineQuantity(line),
                Title = CartDisplayHelper.ItemName(line),
                MustWeigh = CartDisplayHelper.LineMustWeigh(line),
            })
            .Where(line => !string.IsNullOrWhiteSpace(line.ProductId) && line.Quantity > 0)
            .GroupBy(line => line.ProductId!, StringComparer.OrdinalIgnoreCase)
            .Select(group => new
            {
                ProductId = group.Key,
                Quantity = group.Sum(line => line.Quantity),
                Title = group.First().Title,
                MustWeigh = group.First().MustWeigh,
            });

        var cart = ResolveCartService();
        foreach (var product in requestedProducts)
        {
            var otherOpenReceipts = _viewModel.Basket.GetQuantityInOtherOpenReceipts(product.ProductId);
            if (StockAvailabilityService.CanAddQuantity(
                    product.ProductId,
                    product.Quantity,
                    cart,
                    excludeDeferredEntryId: entry.Id,
                    additionalReserved: otherOpenReceipts))
                continue;

            // allowOverride намеренно не передаётся здесь: возобновление отложенного чека
            // проверяет остаток заново уже после того, как товар мог быть распродан другим
            // кассиром — переопределение нуля остатка не должно молча удвоить продажу.
            await ShowNoStockBlockedAsync(
                    product.Title,
                    product.ProductId,
                    product.MustWeigh,
                    excludeDeferredEntryId: entry.Id)
                .ConfigureAwait(true);
            return false;
        }

        return true;
    }

    private static void ApplyDeferredOrderDiscount(ICartService cart, JsonElement cartRoot)
    {
        if (cartRoot.ValueKind != JsonValueKind.Object)
            return;

        var pct = cartRoot.TryGetProperty("order_discount_percent", out var p)
            ? FormatDiscountScalar(p)
            : "";
        var sum = cartRoot.TryGetProperty("order_discount_total", out var t)
            ? FormatDiscountMoney(t)
            : "";

        if (string.IsNullOrEmpty(pct) && string.IsNullOrEmpty(sum))
            return;

        ReceiptSnapshotCartEditor.PatchOrderDiscount(cart, pct, sum);
    }

    private static string FormatDiscountScalar(JsonElement value) =>
        JsonNumericReader.ToDouble(value).ToString("0.##", CultureInfo.InvariantCulture);

    private static string FormatDiscountMoney(JsonElement value) =>
        CartDisplayHelper.FormatMoney(JsonNumericReader.ToDouble(value));

    private static CatalogProductTileVm? ResolveCatalogProductForCartLine(JsonElement line, string productId)
    {
        var fromCache = LocalProductRepository.Instance.TryGetTileBySku(productId)
            ?? CatalogCacheService.Products.FirstOrDefault(p =>
                string.Equals(p.Id, productId, StringComparison.OrdinalIgnoreCase));
        if (fromCache != null)
            return fromCache;

        var title = CartDisplayHelper.ItemName(line);
        if (string.IsNullOrWhiteSpace(title))
            title = productId;

        var price = CartDisplayHelper.FormatMoney(CartDisplayHelper.UnitPrice(line));
        var mustWeigh = CartDisplayHelper.LineMustWeigh(line);
        return new CatalogProductTileVm(productId, title, price + " " + Tr.T("сом", "сом", "som", "som", "so'm") /* 2026-10-27 (Н-19): валюта на языке кассы; цену разбирает регулярка по цифрам */, mustWeigh);
    }

    /// <summary>
    /// Показывает предупреждение о нехватке остатка. Возвращает true только когда
    /// <paramref name="allowOverride"/> задан И кассир нажал «Подтвердить и добавить» — в этом
    /// случае вызывающий код должен добавить товар в чек как обычно (см.
    /// RecordInsufficientStockOverride). Если кассир вместо этого выбрал «Показать похожие
    /// товары» и выбрал один из них (AI-фичи 2026-09-03, п.12), этот метод сам добавляет
    /// выбранный товар в чек (через AddProductFromCatalogAsync) и возвращает false — вызывающий
    /// код должен просто прекратить обработку ИСХОДНОГО товара, что и делает существующий
    /// паттерн "if (!await ShowNoStockBlockedAsync(...)) return;".
    /// </summary>
    private async Task<bool> ShowNoStockBlockedAsync(
        string productName,
        string productId,
        bool mustWeigh,
        string? excludeDeferredEntryId = null,
        bool allowOverride = false)
    {
        if (TrainingMode.IsActive) // 2026-11-13 (Н-1): учебная продажа остаток не проверяет и склад не трогает
            return true;
        var warehouse = StockAvailabilityService.GetWarehouseQuantity(productId);
        var deferred = StockAvailabilityService.CalculateReservedQuantity(productId, excludeDeferredEntryId);
        var otherOpenReceipts = _viewModel.Basket.GetQuantityInOtherOpenReceipts(productId);
        var reservedElsewhere = deferred + otherOpenReceipts;
        var cart = ResolveCartService();
        var inCurrentCart = StockAvailabilityService.GetCurrentCartQuantity(productId, cart);
        var available = StockAvailabilityService.GetAvailableToAdd(
            productId,
            cart,
            excludeDeferredEntryId,
            additionalReserved: otherOpenReceipts);

        var alternatives = FindAlternativesInCategory(productId);

        var dialog = new NoStockDialog(
            productName,
            warehouse,
            inCurrentCart,
            reservedElsewhere,
            available,
            mustWeigh,
            allowOverride,
            hasAlternatives: alternatives.Count > 0);
        var owner = PosDialogHost.ResolveOwner(this);
        var confirmed = await dialog.ShowDialog<bool?>(owner).ConfigureAwait(true) == true;

        if (!confirmed && dialog.RequestedAlternatives)
        {
            var chosen = await ProductAlternativesDialog.ShowAsync(owner, alternatives).ConfigureAwait(true);
            if (chosen != null)
                await AddProductFromCatalogAsync(chosen).ConfigureAwait(true);
        }

        return confirmed;
    }

    /// <summary>Товары той же категории с реальным остатком на складе > 0, кроме самого товара
    /// (AI-фичи 2026-09-03, п.12 — предлагается вместо отсканированного, если его нет в наличии).
    /// Без категории или без совпадений возвращает пустой список — тогда кнопка "Показать
    /// похожие" в NoStockDialog просто не показывается.</summary>
    private static List<(CatalogProductTileVm Product, string Reason)> FindAlternativesInCategory(string productId)
    {
        var current = CatalogCacheService.Products.FirstOrDefault(p => p.Id == productId);
        if (current is null)
            return new List<(CatalogProductTileVm, string)>();

        // 2026-10-02, владелец: «альтернатива, если товар закончился, как в аптеках» — сначала то же
        // действующее вещество, затем похожее название, затем та же категория (ProductAlternatives).
        return ProductAlternatives.Find(current, CatalogCacheService.Products);
    }

    /// <summary>Пополнение склада, запрошенное из строки чека (кнопка «+» или ручной ввод
    /// количества). Плитку товара берём из того же кэша каталога, что и остальная касса, —
    /// дальше работает ровно та же процедура, что и при добавлении товара из каталога.</summary>
    private async Task<bool> ReplenishStockForProductAsync(string productId, double neededQuantity, bool mustWeigh)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return false;

        var tile = CatalogCacheService.Products.FirstOrDefault(p =>
            string.Equals(p.Id, productId, StringComparison.OrdinalIgnoreCase));
        if (tile == null)
        {
            _prompts.ShowError(Tr.T(
                "Товар не найден в каталоге — пополнение недоступно.",
                "Товар каталогдон табылган жок — толуктоо мүмкүн эмес.",
                "Product not found in the catalog — restocking is unavailable.",
                "Ürün katalogda bulunamadı — stok eklenemiyor.",
                "Mahsulot katalogda topilmadi — to'ldirish mumkin emas."));
            return false;
        }

        return await TryReplenishStockForOverrideAsync(tile, neededQuantity, mustWeigh).ConfigureAwait(true);
    }

    /// <summary>
    /// Второй шаг после «Подтвердить и добавить»: кассир указывает, сколько реально
    /// добавить на склад. Значение проводится через тот же серверный инвентаризационный
    /// акт, что использует «Ревизия» в Складе (см. WarehouseViewModel.CommitRevisionAsync) —
    /// это гарантирует, что остаток в каталоге/базе действительно обновится, а не просто
    /// "виртуально" обойдёт проверку. Возвращает true только если акт реально проведён —
    /// вызывающий код должен добавить товар в чек и продолжить продажу ТОЛЬКО в этом случае.
    /// </summary>
    private async Task<bool> TryReplenishStockForOverrideAsync(
        CatalogProductTileVm vm, double suggestedQty, bool mustWeigh, double piecesPerPackage = 0)
    {
        if (TrainingMode.IsActive) // 2026-11-13 (Н-1): учебная продажа остаток не проверяет и склад не трогает
            return true;
        var addDialog = new AddStockQuantityDialog(vm.Title, suggestedQty, mustWeigh);
        var owner = PosDialogHost.ResolveOwner(this);
        var addQty = await addDialog.ShowDialog<double?>(owner).ConfigureAwait(true);
        if (addQty is not > 0)
            return false;

        // 2026-12-23 (аудит №3 кассы, п. 1): пополнение при продаже — то же правило, что у продажи в минус: владелец/админ или право «Склад: редактирование» — подтверждение
        // (окно «Не хватает» + количество), кассир без права — только PIN владельца (проверка на сервере). Кто разрешил — в журнал и в «Некорректные чеки».
        var stockRight = EmployeeAccessGate.CurrentUserIsOwnerOrAdmin()
            || (App.AppHost?.Services.GetService(typeof(IPermissionService)) as IPermissionService)?.HasPermission(PosPermissions.EditProducts) == true;
        var approvedBy = await ReplenishOnSaleGate.AuthorizeAsync(stockRight,
            !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName : PosApp.CurrentUserId, vm.Title,
            () => ExpiredSaleGuard.AskOwnerPinAsync(reason: Tr.T(
                "Пополнить склад при продаже может только владелец или сотрудник с правом «Склад». Нужен PIN владельца.",
                "Сатуу учурунда кампаны ээси же «Склад» укугу бар кызматкер гана толуктай алат. Ээсинин PIN коду керек.",
                "Only the owner or an employee with the “Warehouse” right can restock during a sale. The owner's PIN is needed.",
                "Satış sırasında depoyu yalnızca sahip veya «Depo» yetkisi olan çalışan doldurabilir. Sahibin PIN'i gerekli.",
                "Sotuv paytida omborni faqat egasi yoki «Ombor» huquqi bor xodim to'ldira oladi. Egasining PIN kodi kerak."))).ConfigureAwait(true);
        if (approvedBy is null)
            return false;

        // 2026-11-05 (аудит №3, Т3-06): пополнение идёт через ProductActions.ChangeStockAsync — тем же путём, что «± Остаток» и списание: свежий остаток с сервера (не из кэша),
        // один акт на действие и запись «акт в пути» (PendingChanges). После обрыва связи/502/504 на «провести» повтор сначала спросит сервер о прошлом акте и НЕ прибавит второй раз
        // (раньше повтор перечитывал уже проведённый остаток и прибавлял addQty ещё раз). Пока прошлое пополнение этого товара в пути — повторное «Пополнить» не запускаем.
        // Срок 8 с — ForegroundWriteAsync: запись не отменяется, итог придёт плашкой. Текст ошибки — человеческий, без сырого ex.Message.
        if (!ReplenishInFlight.TryAdd(vm.Id, 0))
        {
            _prompts.ShowError(Tr.T("Пополнение этого товара ещё идёт на сервере — подождите ответа и не нажимайте «Пополнить» ещё раз.",
                "Бул товардын толуктоосу серверде дагы уланууда — жоопту күтүңүз, «Толуктоо» баскычын кайра баспаңыз.",
                "The restock of this product is still in progress on the server — wait for the answer and do not press “Restock” again.",
                "Bu ürünün stok eklemesi sunucuda sürüyor — yanıtı bekleyin, «Stok ekle»'ye tekrar basmayın.",
                "Bu mahsulotni to'ldirish serverda davom etmoqda — javobni kuting, «To'ldirish»ni qayta bosmang."));
            return false;
        }

        var released = false;
        try
        {
            var productTitle = vm.Title;
            // 2026-12-23 (аудит №4 кассы, п. 1, Б-1): при поштучной продаже кассир вводит ШТУКИ, а остаток хранится в пачках — в акт уходит штуки ÷ штук в пачке
            // (раньше +5 «пачек» вместо 0,25 — остаток завышался в 20 раз).
            var stockQty = ReplenishOnSaleGate.ToStockUnits(addQty.Value, piecesPerPackage);
            var write = await ServerAnswerWait.ForegroundWriteAsync("inventory/replenish",
                t => ProductActions.ChangeStockAsync(vm.Id, stockQty, null, "Пополнение при продаже (нехватка остатка)", null, t)).ConfigureAwait(true);

            if (write.Pending)
            {
                released = true; // освободится по окончании фонового ответа
                _ = write.Completion.ContinueWith(done => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    ReplenishInFlight.TryRemove(vm.Id, out _);
                    if (done.IsCompletedSuccessfully && done.Result.Ok)
                    {
                        _prompts.ShowToast(Tr.T($"Пополнение «{productTitle}» проведено на сервере — проверьте остаток и добавьте товар в чек.",
                            $"«{productTitle}» толуктоосу серверде өткөрүлдү — калдыкты текшерип, товарды чекке кошуңуз.",
                            $"Restock of “{productTitle}” was posted on the server — check the stock and add the product to the receipt.",
                            $"«{productTitle}» stok eklemesi sunucuda işlendi — stoğu kontrol edip ürünü fişe ekleyin.",
                            $"«{productTitle}» to'ldirishi serverda o'tkazildi — qoldiqni tekshirib, mahsulotni chekka qo'shing."));
                        _viewModel.Catalog.RefreshCatalogCommand.Execute(null);
                    }
                    else
                        _prompts.ShowToast(done.IsCompletedSuccessfully ? done.Result.Message
                            : Tr.T($"Пополнение «{productTitle}» не выполнено на сервере.", $"«{productTitle}» толуктоосу серверде аткарылган жок.",
                                $"Restock of “{productTitle}” failed on the server.", $"«{productTitle}» stok eklemesi sunucuda başarısız oldu.", $"«{productTitle}» to'ldirishi serverda bajarilmadi."), true);
                }), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                _prompts.ShowError(ServerAnswerWait.SlowMessage + " " + Tr.T("Пополнение склада продолжается на сервере — в чек товар не добавлен, проверьте остаток и повторите чуть позже (не нажимайте «Пополнить» ещё раз сразу).",
                    "Кампаны толуктоо серверде уланууда — товар чекке кошулган жок, калдыкты текшерип, бир аздан кийин кайра аракет кылыңыз («Толуктоо» баскычын дароо кайра баспаңыз).",
                    "The restock continues on the server — the product was not added to the receipt; check the stock and retry a bit later (do not press “Restock” again right away).",
                    "Stok ekleme sunucuda sürüyor — ürün fişe eklenmedi; stoğu kontrol edip biraz sonra tekrar deneyin («Stok ekle»'ye hemen tekrar basmayın).",
                    "Omborni to'ldirish serverda davom etmoqda — mahsulot chekka qo'shilmadi; qoldiqni tekshirib, birozdan keyin qayta urinib ko'ring («To'ldirish»ni darhol qayta bosmang)."));
                return false;
            }

            var result = write.Value!;
            if (!result.Ok)
            {
                _prompts.ShowError(result.Message);
                return false;
            }

            // Плитка и сохранённый остаток уже обновлены внутри ChangeStockAsync; плюс настоящая синхронизация каталога в фоне — подтягивает авторитетный остаток.
            _viewModel.Catalog.RefreshCatalogCommand.Execute(null);
            _viewModel.Basket.RecordInsufficientStockOverride(
                vm.Title, suggestedQty, addQty.Value, mustWeigh ? "кг" : "шт.", approvedBy); // 2026-12-23: + кто разрешил
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Пополнение при продаже: сбой {ex.GetType().Name}: {ex.Message}", "WARNING");
            // Запись «акт в пути» осталась в ProductActions — повтор сначала проверит прошлый акт.
            _prompts.ShowError(ex is OperationCanceledException or ServerNotAnsweringException
                ? ServerAnswerWait.SlowMessage + " " + Tr.T("Пополнение склада не подтверждено — проверьте остаток и повторите: касса сначала проверит прошлый акт и не прибавит остаток дважды.",
                    "Кампаны толуктоо ырасталган жок — калдыкты текшерип, кайра аракет кылыңыз: касса адегенде мурунку актыны текшерет жана калдыкты эки жолу кошпойт.",
                    "The restock was not confirmed — check the stock and try again: the till will first check the previous document and will not add the stock twice.",
                    "Stok ekleme doğrulanmadı — stoğu kontrol edip tekrar deneyin: kasa önce önceki belgeyi kontrol eder ve stoğu iki kez eklemez.",
                    "Omborni to'ldirish tasdiqlanmadi — qoldiqni tekshirib, qayta urinib ko'ring: kassa avval oldingi hujjatni tekshiradi va qoldiqni ikki marta qo'shmaydi.")
                : ServerOutageMonitor.FriendlyError(ex));
            return false;
        }
        finally
        {
            if (!released)
                ReplenishInFlight.TryRemove(vm.Id, out _);
        }
    }

    /// <summary>2026-11-05 (аудит №3, Т3-06): товары, по которым пополнение при продаже ещё идёт на сервере (повторное «Пополнить» блокируется).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ReplenishInFlight = new(StringComparer.OrdinalIgnoreCase);

    private ICartService ResolveCartService() =>
        _cartService ??= App.GetRequiredService<ICartService>();

    private IDeferredCartService ResolveDeferredCartService() =>
        _deferredCartService ??= App.GetRequiredService<IDeferredCartService>();

    /// <param name="rule">2026-10-26 (ХМ2): правило дробной единицы «Хозтоваров» (м, м², л); null — как раньше, до целого.</param>
    private static double ParseManualQuantity(string raw, bool mustWeigh, QuantityRule? rule = null)
    {
        raw = (raw ?? "1").Trim().Replace(',', '.');
        if (!double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var qty))
            return 0;

        if (!mustWeigh && rule != null)
            return qty > 0 ? QuantityRules.Normalize(qty, rule) : 0;
        return mustWeigh ? Math.Round(qty, 3) : Math.Round(qty, 0, MidpointRounding.AwayFromZero);
    }

    /// <summary>«Сменить кассира» (бэклог 2026-09-03, этап 10) — открывает SwitchCashierDialog,
    /// вся реальная логика — в ValidateAndSwitchCashierAsync.</summary>
    internal Task SwitchCashierAsync() =>
        SwitchCashierDialog.ShowAsync(this, ValidateAndSwitchCashierAsync, SwitchCashierByBadgeAsync);

    /// <summary>2026-11-27 (вечер, баг с кассы клиента): смена кассира по QR-бейджу — проверка бейджа (отзыв, срок, перебор, PIN),
    /// затем то же, что у «Сменить» по паролю (ValidateAndSwitchCashierCoreAsync: закрытие смены прежнего кассира, переключение входа).
    /// Нет сохранённого входа сотрудника на этой кассе — «один раз войдите паролем», логин подставляется. Код бейджа нигде не показывается.</summary>
    internal async Task<(SwitchCashierOutcome Outcome, string? ErrorMessage, string? PrefillLogin)> SwitchCashierByBadgeAsync(string raw, Window dialogOwner)
    {
        if (AppMode.IsOwner)
            return (SwitchCashierOutcome.InvalidCredentials, Tr.T("Вход по QR-бейджу — только в кассе.", "QR-бейдж менен кирүү — кассада гана.", "QR badge sign-in works only in the till.", "QR rozetle giriş yalnızca kasada.", "QR-beydj bilan kirish — faqat kassada."), null);
        // 2026-11-28 (вход по QR-бейджу на сервере): проверяет сервер, дальше — та же смена кассира, что по паролю (закрытие смены прежнего, переключение входа). Сервер не обслужил — локальная схема ниже.
        if (CashierBadgeServer.LoginActive)
        {
            var fellBack = false;
            var (srvOutcome, srvMessage) = await ValidateAndSwitchCashierCoreAsync(async () =>
            {
                var r = await CashierBadgeServerFlow.TryAsync(dialogOwner, raw, rememberMe: false).ConfigureAwait(true);
                if (r is not null)
                    return r;
                fellBack = true;
                return AuthenticationResult.Failed(AuthenticationFailure.ServerError, "");
            }, "").ConfigureAwait(true);
            if (!fellBack)
            {
                LoginWindow.LogBadgeAudit(srvOutcome == SwitchCashierOutcome.Success ? "badge_switch" : "badge_denied", App.CurrentUserId,
                    CashierBadgeCode.TryParse(raw, out var srvId, out _) ? srvId : null, "server:" + srvOutcome);
                return (srvOutcome, srvMessage, null);
            }
        }
        var login = LoginWindow.CreateBadgeLogin();
        var check = login.Check(raw);
        if (check.Status != CashierBadgeStatus.Ok || check.Record is null)
        {
            if (check.Status != CashierBadgeStatus.NotBadge)
                LoginWindow.LogBadgeAudit("badge_denied", App.CurrentUserId, check.Record?.Id, "switch:" + check.Status);
            return (SwitchCashierOutcome.InvalidCredentials, CashierBadgeRegistry.Message(check.Status, check.Wait), null);
        }
        var record = check.Record;
        if (record.RequiresPin)
        {
            var pin = await CashierBadgePinWindow.AskAsync(dialogOwner, record.Name).ConfigureAwait(true);
            if (pin is null)
                return (SwitchCashierOutcome.InvalidCredentials, Tr.T("PIN бейджа не введён.", "Бейдждин PIN-коду киргизилген жок.", "Badge PIN was not entered.", "Rozet PIN'i girilmedi.", "Beydj PIN-kodi kiritilmadi."), null);
            if (!login.CheckPin(record, pin))
            {
                LoginWindow.LogBadgeAudit("badge_denied", App.CurrentUserId, record.Id, "switch:WrongPin");
                return (SwitchCashierOutcome.InvalidCredentials, Tr.T("Неверный PIN бейджа.", "Бейдждин PIN-коду туура эмес.", "Wrong badge PIN.", "Rozet PIN'i yanlış.", "Beydj PIN-kodi noto'g'ri."), null);
            }
        }
        if (!login.HasSavedLogin(record))
            return (SwitchCashierOutcome.InvalidCredentials, SwitchNeedPasswordText(record), record.Login);

        var (outcome, message) = await ValidateAndSwitchCashierCoreAsync(
            () => login.LoginAsync(record, rememberMe: false), record.Login ?? "").ConfigureAwait(true);
        if (outcome == SwitchCashierOutcome.Success)
            LoginWindow.LogBadgeAudit("badge_switch", App.CurrentUserId, record.Id, "ok");
        else if (outcome == SwitchCashierOutcome.InvalidCredentials && !login.HasSavedLogin(record))
            return (outcome, SwitchNeedPasswordText(record), record.Login); // сервер отверг сохранённый вход
        return (outcome, message, null);
    }

    private static string SwitchNeedPasswordText(CashierBadgeRecord record)
    {
        var who = string.IsNullOrWhiteSpace(record.Name) ? "" : $" ({record.Name})";
        return Tr.T($"Бейдж принят{who}, но на этой кассе по нему ещё не входили. Один раз войдите паролем — дальше хватит бейджа.",
            $"Бейдж кабыл алынды{who}, бирок бул кассада аны менен али кирише элек. Бир жолу сырсөз менен кириңиз — андан ары бейдж жетиштүү.",
            $"Badge accepted{who}, but it has not been used on this till yet. Sign in with the password once — after that the badge is enough.",
            $"Rozet kabul edildi{who}, ama bu kasada henüz kullanılmadı. Bir kez şifreyle girin — sonrası için rozet yeterli.",
            $"Beydj qabul qilindi{who}, lekin bu kassada u bilan hali kirilmagan. Bir marta parol bilan kiring — keyin beydj yetarli.");
    }

    private bool _badgeSwitchBusy;

    /// <summary>2026-11-27 (вечер): скан бейджа на открытой кассе (поиск, чек, сканер-клавиатура) — не товар: спрашиваем
    /// «Сменить кассира на …? Смена будет закрыта», без автосмены втихую. Повторный скан, пока идёт вопрос/смена, игнорируется.</summary>
    public void OnCashierBadgeScanned(string raw) => _ = OnCashierBadgeScannedAsync(raw);

    private async Task OnCashierBadgeScannedAsync(string raw)
    {
        if (_badgeSwitchBusy)
            return;
        _badgeSwitchBusy = true;
        try
        {
            if (AppMode.IsOwner)
                return;
            // 2026-11-28 (вход по QR-бейджу на сервере): имя владельца бейджа до проверки сервером неизвестно — вопрос без имени, дальше SwitchCashierByBadgeAsync (сервер → при сбое локальная схема).
            if (CashierBadgeServer.LoginActive && CashierBadgeServer.NormalizeCode(raw) is not null)
            {
                var okServer = await PosConfirmDialog.ShowModalAsync(this,
                    Tr.T("Бейдж кассира: смена кассира", "Кассирдин бейджи: кассирди алмаштыруу", "Cashier badge: switch cashier", "Kasiyer rozeti: kasiyer değiştir", "Kassir beydji: kassirni almashtirish"),
                    Tr.T("Сменить кассира по QR-бейджу? Текущая смена будет закрыта.", "Кассирди QR-бейдж боюнча алмаштырасызбы? Учурдагы смена жабылат.",
                        "Switch the cashier by the QR badge? The current shift will be closed.", "Kasiyer QR rozetle değiştirilsin mi? Mevcut vardiya kapatılacak.", "Kassir QR-beydj bo'yicha almashtirilsinmi? Joriy smena yopiladi."),
                    Tr.T("Сменить", "Алмаштыруу", "Switch", "Değiştir", "Almashtirish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                    PosConfirmAccent.Danger, enterCancels: true).ConfigureAwait(true);
                if (!okServer)
                    return;
                var (srvOutcome, srvMessage, _) = await SwitchCashierByBadgeAsync(raw, this).ConfigureAwait(true);
                if (srvOutcome == SwitchCashierOutcome.InvalidCredentials && !string.IsNullOrWhiteSpace(srvMessage))
                    _prompts.ShowWarning(srvMessage);
                return;
            }
            var login = LoginWindow.CreateBadgeLogin();
            var check = login.Check(raw);
            if (check.Status != CashierBadgeStatus.Ok || check.Record is null)
            {
                if (check.Status != CashierBadgeStatus.NotBadge)
                {
                    LoginWindow.LogBadgeAudit("badge_denied", App.CurrentUserId, check.Record?.Id, "open:" + check.Status);
                    _prompts.ShowWarning(CashierBadgeRegistry.Message(check.Status, check.Wait));
                }
                return;
            }
            var record = check.Record;
            var name = string.IsNullOrWhiteSpace(record.Name) ? (record.Login ?? "?") : record.Name;
            var current = App.CurrentUserId;
            if (!string.IsNullOrWhiteSpace(current)
                && string.Equals(current.Trim(), record.EmployeeId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _prompts.ShowWarning(Tr.T($"Бейдж кассира «{name}» — он уже за кассой.", $"«{name}» кассиринин бейджи — ал азыр кассада.",
                    $"Badge of cashier “{name}” — they are already at the till.", $"«{name}» kasiyerinin rozeti — zaten kasada.", $"«{name}» kassirining beydji — u allaqachon kassada."));
                return;
            }
            var ok = await PosConfirmDialog.ShowModalAsync(this,
                Tr.T("Бейдж кассира: смена кассира", "Кассирдин бейджи: кассирди алмаштыруу", "Cashier badge: switch cashier", "Kasiyer rozeti: kasiyer değiştir", "Kassir beydji: kassirni almashtirish"),
                Tr.T($"Сменить кассира на «{name}»? Текущая смена будет закрыта.", $"Кассирди «{name}» менен алмаштырасызбы? Учурдагы смена жабылат.",
                    $"Switch cashier to “{name}”? The current shift will be closed.", $"Kasiyer «{name}» olarak değiştirilsin mi? Mevcut vardiya kapatılacak.", $"Kassir «{name}»ga almashtirilsinmi? Joriy smena yopiladi."),
                Tr.T("Сменить", "Алмаштыруу", "Switch", "Değiştir", "Almashtirish"),
                Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                PosConfirmAccent.Danger, enterCancels: true).ConfigureAwait(true);
            if (!ok)
                return;
            var (outcome, message, _) = await SwitchCashierByBadgeAsync(raw, this).ConfigureAwait(true);
            if (outcome == SwitchCashierOutcome.InvalidCredentials && !string.IsNullOrWhiteSpace(message))
                _prompts.ShowWarning(message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Смена кассира по бейджу на открытой кассе: сбой ({ex.GetType().Name}).", "WARNING");
        }
        finally
        {
            _badgeSwitchBusy = false;
        }
    }

    /// <summary>
    /// Проверяет логин/пароль НОВОГО кассира на сервере, и только при успехе закрывает текущую
    /// смену (от имени СТАРОГО кассира — см. комментарий про снимок сессии ниже) и переключает
    /// активную сессию. Ничего не меняется, пока данные не верны — явное требование пользователя
    /// ("не выходит из аккаунта пока не вводит правильный логин и пароль").
    ///
    /// ВАЖНАЯ ДЕТАЛЬ БЕЗОПАСНОСТИ: OnlineOfflineAuthenticationService.LoginAsync при 400/401/403
    /// вызывает _api.ClearSession() — это стирает токены ТЕКУЩЕГО (ещё легитимно вошедшего)
    /// кассира тоже, если новый пароль введён неверно. Поэтому здесь делается снимок текущих
    /// токенов ДО попытки входа и восстановление через RestoreOfflineSession при неудаче —
    /// иначе опечатка в пароле нового кассира вышибала бы старого из системы.
    /// </summary>
    private Task<(SwitchCashierOutcome Outcome, string? ErrorMessage)> ValidateAndSwitchCashierAsync(
        string email, string password) =>
        ValidateAndSwitchCashierCoreAsync(
            () => App.GetRequiredService<IOnlineOfflineAuthenticationService>().LoginAsync(email, password, rememberMe: false, CancellationToken.None),
            email);

    /// <summary>2026-11-27 (вечер): общая часть смены кассира — вход нового (паролем или по бейджу, <paramref name="loginNew"/>),
    /// проверки и закрытие смены прежнего; <paramref name="email"/> — для сравнения «тот же кассир».</summary>
    private async Task<(SwitchCashierOutcome Outcome, string? ErrorMessage)> ValidateAndSwitchCashierCoreAsync(
        Func<Task<AuthenticationResult>> loginNew, string email)
    {
        // 2026-10-18, аудит: снимок ПОЛНОГО входа (токены + профиль с ролью/доступами + филиал + ИНН компании).
        // Раньше восстанавливались только токены — после неверного пароля до перезапуска у владельца
        // пропадали Настройки/склад, а код удаления с сайта не учитывался.
        var apiClient = App.GetRequiredService<NurMarketApiClient>();
        var oldState = apiClient.CaptureSessionState();

        // 2026-09-26: LoginAsync с rememberMe: false СТИРАЕТ сохранённый вход кассы — после любой
        // смены кассира следующий запуск кассы открывался на окне входа (живой случай). Запоминаем
        // сохранённый вход и в конце кладём на место нужный: нового кассира или прежний.
        var sessionStore = App.GetRequiredService<IAuthSessionManager>();
        UserSession? savedBefore = null;
        try
        {
            savedBefore = await sessionStore.LoadSessionAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Смена кассира: сохранённый вход не прочитан: {ex.Message}", "AUTH");
        }

        async Task RestoreSavedLoginAsync()
        {
            if (savedBefore == null)
                return;
            try
            {
                await sessionStore.SaveSessionAsync(savedBefore).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Смена кассира: прежний сохранённый вход не восстановлен: {ex.Message}", "AUTH");
            }
        }

        AuthenticationResult result;
        try
        {
            result = await loginNew().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Смена кассира: вход не выполнен ({ex.GetType().Name}: {ex.Message}).", "WARNING"); // 2026-11-13 (Н-4): сырой текст — в журнал
            await RestoreSavedLoginAsync().ConfigureAwait(true);
            apiClient.RestoreSessionState(oldState);
            return (SwitchCashierOutcome.InvalidCredentials,
                Tr.T($"Не удалось выполнить вход: {ServerOutageMonitor.UserText(ex)}", $"Кирүү мүмкүн болгон жок: {ServerOutageMonitor.UserText(ex)}",
                    $"Could not sign in: {ServerOutageMonitor.UserText(ex)}", $"Giriş yapılamadı: {ServerOutageMonitor.UserText(ex)}", $"Tizimga kirib bo'lmadi: {ServerOutageMonitor.UserText(ex)}"));
        }

        if (!result.IsSuccess || result.Session is null)
        {
            // На всякий случай восстанавливаем снимок даже при "мягких" отказах (сеть/сервер) —
            // LoginAsync их не трогает, но явное восстановление здесь безопаснее, чем полагаться
            // на то, что реализация никогда не изменится.
            await RestoreSavedLoginAsync().ConfigureAwait(true);
            apiClient.RestoreSessionState(oldState);
            return (SwitchCashierOutcome.InvalidCredentials, result.ErrorMessage);
        }

        var newSession = result.Session;
        // 2026-10-18: новый вход целиком (профиль с доступами из ответа сервера, а не урезанный из сессии).
        var newState = apiClient.CaptureSessionState();

        // 2026-10-18, ревью решений владельца: «смена» на самого себя — не смена кассира (иначе обходила бы доступ
        // «Смены» при закрытии смены). Сравнение по id, запасное — по email, без учёта регистра.
        static string? PayloadEmail(System.Text.Json.JsonElement payload)
        {
            if (payload.ValueKind != System.Text.Json.JsonValueKind.Object)
                return null;
            if (payload.TryGetProperty("email", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String)
                return e.GetString();
            return payload.TryGetProperty("user", out var u) && u.ValueKind == System.Text.Json.JsonValueKind.Object
                   && u.TryGetProperty("email", out var ue) && ue.ValueKind == System.Text.Json.JsonValueKind.String
                ? ue.GetString()
                : null;
        }
        var oldUserId = App.CurrentUserId;
        var oldEmail = PayloadEmail(oldState.UserPayload);
        var sameUser = (!string.IsNullOrWhiteSpace(oldUserId) && !string.IsNullOrWhiteSpace(newSession.UserId)
                        && string.Equals(oldUserId.Trim(), newSession.UserId.Trim(), StringComparison.OrdinalIgnoreCase))
                       || (!string.IsNullOrWhiteSpace(oldEmail)
                           && (string.Equals(oldEmail.Trim(), newSession.Login?.Trim(), StringComparison.OrdinalIgnoreCase)
                               || string.Equals(oldEmail.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase)));
        if (sameUser)
        {
            await RestoreSavedLoginAsync().ConfigureAwait(true);
            apiClient.RestoreSessionState(oldState);
            PosLogger.Log("Смена кассира: введён тот же кассир — смена не меняется.", "AUTH");
            return (SwitchCashierOutcome.InvalidCredentials,
                Tr.T("Это тот же кассир — смена не меняется.", "Бул ошол эле кассир — смена өзгөрбөйт.",
                    "This is the same cashier — the shift stays as it is.", "Bu aynı kasiyer — vardiya değişmiyor.",
                    "Bu o'sha kassir — smena o'zgarmaydi."));
        }

        // 2026-10-18, аудит доступов: новому кассиру нужен доступ «Интерфейс кассира» — иначе остаёмся под прежним.
        if (!_permissions.HasPermission(PosPermissions.ViewCashier))
        {
            await RestoreSavedLoginAsync().ConfigureAwait(true);
            apiClient.RestoreSessionState(oldState);
            PosLogger.Log("Смена кассира: у нового кассира нет доступа «Интерфейс кассира».", "AUTH");
            return (SwitchCashierOutcome.InvalidCredentials, PermissionService.CashierWorkDeniedMessage(PosPermissions.ViewCashier));
        }

        // Закрываем смену от имени СТАРОГО кассира — временно возвращаем его вход (2026-10-18: целиком,
        // с ролью и доступами), чтобы отчёт/инкассация были атрибутированы правильно, как при обычном
        // ручном закрытии смены.
        apiClient.RestoreSessionState(oldState);
        var hadOpenShift = _session.IsShiftOpen;
        if (hadOpenShift)
        {
            try
            {
                // 2026-10-18, решение владельца: передача кассы — закрытие смены без проверки доступа «Смены».
                await CloseShiftAsync(confirmUnfinishedReceipt: true, allowWithoutShiftsRight: true).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                // 2026-10-18, ревью безопасности: сбой посреди смены кассира — остаёмся под прежним кассиром
                // целиком: и в памяти, и в сохранённом входе (auth.dat).
                PosLogger.Log($"Смена кассира: закрытие смены упало ({ex.GetType().Name}: {ex.Message}) — остаёмся под прежним.", "AUTH");
                apiClient.RestoreSessionState(oldState);
                await RestoreSavedLoginAsync().ConfigureAwait(true);
                return (SwitchCashierOutcome.InvalidCredentials,
                    Tr.T($"Не удалось закрыть смену: {ServerOutageMonitor.UserText(ex)}", $"Сменаны жабуу мүмкүн болгон жок: {ServerOutageMonitor.UserText(ex)}",
                        $"Could not close the shift: {ServerOutageMonitor.UserText(ex)}", $"Vardiya kapatılamadı: {ServerOutageMonitor.UserText(ex)}", $"Smenani yopib bo'lmadi: {ServerOutageMonitor.UserText(ex)}"));
            }
            if (_session.IsShiftOpen)
            {
                // Кассир отменил закрытие смены (или не подтвердил потерю незавершённого чека) —
                // остаёмся под старым кассиром, ничего больше не трогаем.
                await RestoreSavedLoginAsync().ConfigureAwait(true);
                return (SwitchCashierOutcome.Cancelled, null);
            }
        }

        // Смена закрыта (или её не было) — переключаемся на нового кассира.
        // 2026-10-18, ревью безопасности (П4): облачные настройки — смена пользователя ДО переключения входа: отложенная
        // отправка прежнего кассира отменяется (иначе ушла бы под новым входом), его ключи ИИ новому не уходят.
        SettingsCloudSync.OnUserChanged(newSession.UserId);
        apiClient.RestoreSessionState(newState);
        // Касса запоминала вход до смены кассира — теперь запоминает нового кассира.
        if (savedBefore != null)
        {
            try
            {
                await sessionStore.SaveSessionAsync(newSession).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Смена кассира: вход нового кассира не сохранён: {ex.Message}", "AUTH");
            }
        }
        _session.CurrentUserId = newSession.UserId;
        _session.CurrentUserDisplayName = newSession.DisplayName;
        _session.PosCashboxDisplayName = newSession.DisplayName;
        _session.ActiveTerminal = newSession.BranchId;
        // 2026-10-23 (аудит, круг 8, В-1): без этого следующий SyncToSession вернул бы в сессию прежнего кассира из PosApp,
        // а меню показывало бы старое имя.
        NurMarketKassa.App.SyncFromSession(_session);
        _viewModel.SideMenu.RefreshSessionInfo();

        App.AuditDb.LogEvent("auth", "switch_cashier", new { userId = newSession.UserId }, newSession.UserId);
        AccountCatalogIsolation.PrepareForAuthenticatedUser("", newSession.UserId);
        App.GetRequiredService<SyncService>().Start();
        // 2026-09-07: новый кассир может относиться к другой компании/тарифу (см. коммент у
        // SideMenuViewModel.CanViewClients) — SideMenuViewModel переживает смену кассира (то же
        // окно, тот же VM), поэтому без явного обновления пункты меню остаются от старого тарифа
        // до следующего открытия меню. Дожидаемся загрузки компании и обновляем меню сразу, а
        // также перепроверяем ID кассы (см. OnCompanyRefreshedAfterCashierSwitchAsync — тот же
        // баг "cashbox: Обязательное поле", что уже был у логаута).
        var previousCompanyId = CompanyInfoService.LastCompany?.Id;
        _ = CompanyInfoService.RefreshAsync(App.AuthApi, CancellationToken.None)
            .ContinueWith(_ => OnCompanyRefreshedAfterCashierSwitchAsync(previousCompanyId), TaskScheduler.FromCurrentSynchronizationContext())
            .Unwrap();

        return (SwitchCashierOutcome.Success, null);
    }

    /// <summary>Вызывается после того, как CompanyInfoService.RefreshAsync успел подтянуть
    /// компанию НОВОГО кассира. Обновляет боковое меню всегда; если компания реально сменилась —
    /// дополнительно сбрасывает кэш ID кассы (App.PosCashboxId/PosApp.PosCashboxId) и сохранённый
    /// PreferredCashboxId в настройках (он мог указывать на кассу СТАРОЙ компании) и заново
    /// прогоняет RefreshShiftStateAsync, чтобы для новой компании подобралась своя касса —
    /// иначе сервер отвечал "cashbox: Обязательное поле" при попытке открыть смену (тот же баг,
    /// что уже был пофикшен для логаута в NavigateToLoginAsync, но не для смены кассира).</summary>
    private async Task OnCompanyRefreshedAfterCashierSwitchAsync(string? previousCompanyId)
    {
        _viewModel.SideMenu.RefreshEntitlements();

        if (string.Equals(previousCompanyId, CompanyInfoService.LastCompany?.Id, StringComparison.Ordinal))
            return;

        // Компания сменилась вместе с кассиром — значит, и локальные данные должны быть
        // её собственными: история продаж, смены, бонусы, отложенные чеки. Раньше здесь
        // сбрасывался только ID кассы, а цифры оставались от прежней компании.
        AccountDataIsolation.SwitchTo(CompanyInfoService.LastCompany?.Id);

        App.PosCashboxId = null;
        PosApp.PosCashboxId = null;
        _session.PosCashboxDisplayName = null;
        UserPreferences.Instance.PreferredCashboxId = null;
        UserPreferences.Instance.PreferredCashboxName = null;
        UserPreferences.Instance.SaveToDisk();

        try
        {
            await RefreshShiftStateAsync(_windowCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
