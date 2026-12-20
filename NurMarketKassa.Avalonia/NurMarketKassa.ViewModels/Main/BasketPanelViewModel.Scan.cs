// 2026-12-18 (волна 2 аудита): вынесено из BasketPanelViewModel.cs без изменений — добавление товара из каталога, очередь сканирования, штрихкоды, поиск на сервере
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
    public void AddProductFromCatalog(CatalogProductTileVm product, string? lineNameOverride = null)
    {
        if (product is null)
            return;

        using var perfSlow = PerfSummary.MeasureSlow("Касса: добавление товара в чек", 150); // 2026-12-18: замер, только строка в журнал при > 150 мс
        try
        {
            EnsureCartInitialized();
            var qty = ParseQuantity(ManualQuantity, product.MustWeigh, QuantityRules.ForTile(product)); // 2026-10-26 (ХМ2)
            if (qty > MaxLineQuantity) // 2026-11-01 (К-07): в «Кол-во» попал штрихкод — товар не добавляем, количество сбрасываем
            {
                ManualQuantity = "1";
                ShowQuantityWarning(QuantityTooLargeMessage());
                return;
            }
            var before = SnapshotQuantities();
            if (string.IsNullOrWhiteSpace(lineNameOverride))
                _cart.AddItem(product, qty);
            else
                _cart.AddItem(product, qty, lineNameOverride);
            SyncLinesAndTotals();
            // Количество всегда сбрасывается на 1 после добавления — иначе следующий товар
            // (в том числе штучный после весового или после упаковки) молча добавится с чужим
            // количеством вместо ожидаемой 1 штуки.
            ManualQuantity = "1";
            AfterProductAdded(before);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    /// <summary>2026-11-26 («По сумме» в окне «Взвесить»): весовой товар на введённую сумму — вес до грамма и точная сумма строки (на сервер уйдёт line_total, чек ровно на сумму).
    /// Нельзя (нет признака сервера, акция, скидка в строке) — вес добавляется обычным способом, вес × цена.</summary>
    public void AddWeighedByAmount(CatalogProductTileVm product, double kg, decimal amount)
    {
        if (product is null || kg <= 0)
            return;

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            if (!ReceiptSnapshotCartEditor.AddWeighedAmount(_cart, product, kg, amount))
                _cart.AddItem(product, kg);
            SyncLinesAndTotals();
            ManualQuantity = "1";
            AfterProductAdded(before);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add (by amount) failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    /// <summary>Поштучная продажа из упаковки: количество и цена строки заданы явно вызывающим
    /// кодом (диалог выбора "Целая пачка / Поштучно"), а не полем ManualQuantity. salePackageId —
    /// ID упаковки на сервере (ProductPackageOption.Id): при оформлении уходит как
    /// "sale_package_id" вместо unit_price, как делает сайт — иначе сервер отклоняет цену за
    /// штуку проверкой "не ниже закупочной", даже если она настроена корректно.</summary>
    public void AddProductFromCatalogWithOverride(
        CatalogProductTileVm product, double quantity, double unitPriceOverride, string? salePackageId = null)
    {
        if (product is null || quantity <= 0)
            return;

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            _cart.AddItem(product, quantity, unitPriceOverride, salePackageId);
            SyncLinesAndTotals();
            AfterProductAdded(before);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add (piece) failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    /// <summary>2026-11-13 (ответ Умара, строймаркет): добавить товар в единице продажи (упаковка 1,44 м²). Количество — в упаковках (поле «Количество» кассы, по умолчанию 1);
    /// остаток проверяется в базовых единицах: чек + это добавление (qty × factor) не больше остатка за вычетом отложенных и других открытых чеков. Не хватает — предупреждение,
    /// строка не добавляется (на сервере продажа не пройдёт). Опт — по режиму «Оптовый» чека, если у упаковки есть оптовая цена.</summary>
    public async Task AddScannedSaleUnitAsync(CatalogProductTileVm product, ProductSaleUnits.Unit unit)
    {
        // 2026-11-14 (ответ Умара 13.11 вечер): сервер знает упаковку только по id — без id не продаём, говорим понятно.
        if (!unit.HasServerId)
        {
            await RunOnUiThreadAsync(() => _prompts.ShowWarning(SaleUnitNotSavedException.Text)).ConfigureAwait(false);
            return;
        }

        var qty = ParseQuantity(ManualQuantity, false);
        if (qty > MaxLineQuantity)
        {
            await RunOnUiThreadAsync(() =>
            {
                ManualQuantity = "1";
                ShowQuantityWarning(QuantityTooLargeMessage());
            }).ConfigureAwait(true);
            return;
        }

        var needed = QuantityRules.ToMoneyDecimal(qty) * unit.Factor;
        var inCart = CartDisplayHelper.EnumerateItems(_cart.Root)
            .Where(it => string.Equals(CartDisplayHelper.TryProductId(it), product.Id, StringComparison.OrdinalIgnoreCase))
            .Sum(it => CartDisplayHelper.LineQuantityInStockUnits(it, product));
        var available = _stockLimitLookup?.Invoke(product.Id, null);
        if (available is { } free && !product.IsService && QuantityRules.ToMoneyDecimal(inCart) + needed > QuantityRules.ToMoneyDecimal(free) + 0.0005m)
        {
            var left = Math.Max(0d, free - inCart).ToString("0.###", CultureInfo.InvariantCulture);
            await RunOnUiThreadAsync(() => _prompts.ShowWarning(Tr.T(
                $"«{product.Title}»: не хватает остатка для {qty:0.###} × {unit.Label(product.Unit)}. Можно добавить ещё {left} {product.Unit}.",
                $"«{product.Title}»: {qty:0.###} × {unit.Label(product.Unit)} үчүн калдык жетишсиз. Дагы {left} {product.Unit} кошсо болот.",
                $"“{product.Title}”: not enough stock for {qty:0.###} × {unit.Label(product.Unit)}. You can add {left} {product.Unit} more.",
                $"«{product.Title}»: {qty:0.###} × {unit.Label(product.Unit)} için stok yetersiz. {left} {product.Unit} daha eklenebilir.",
                $"«{product.Title}»: {qty:0.###} × {unit.Label(product.Unit)} uchun qoldiq yetarli emas. Yana {left} {product.Unit} qo'shish mumkin."))).ConfigureAwait(false);
            return;
        }

        await RunOnUiThreadAsync(() => AddSaleUnitFromCatalog(product, unit, qty)).ConfigureAwait(true);
    }

    /// <summary>2026-11-13: строка чека в единице продажи (см. <see cref="AddScannedSaleUnitAsync"/>); оптовая цена упаковки — в оптовом режиме чека.</summary>
    public void AddSaleUnitFromCatalog(CatalogProductTileVm product, ProductSaleUnits.Unit unit, double quantity)
    {
        if (product is null || unit is null || quantity <= 0)
            return;
        if (!unit.HasServerId) // 2026-11-14: упаковка без id ещё не сохранена на сервере
        {
            _prompts.ShowWarning(SaleUnitNotSavedException.Text);
            return;
        }

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            _cart.AddSaleUnitItem(product, unit.Key, quantity, _isWholesaleMode && unit.WholesalePrice is > 0m);
            SyncLinesAndTotals();
            ManualQuantity = "1";
            AfterProductAdded(before);
            CartMessage = $"{unit.Label(product.Unit)} × {quantity:0.###}";
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add (sale unit) failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    /// <summary>2026-10-01, магазин одежды: вариант товара (размер/цвет) по цене варианта.</summary>
    public void AddVariantFromCatalog(
        CatalogProductTileVm product, double quantity, double unitPrice, string variantId, string label, string? size, string? color)
    {
        if (product is null || quantity <= 0 || string.IsNullOrWhiteSpace(variantId))
            return;

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            _cart.AddVariantItem(product, quantity, unitPrice, variantId, label, size, color);
            SyncLinesAndTotals();
            AfterProductAdded(before);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add (variant) failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    // ── 2026-11-06 (Д4-06, VM): отклик на добавление — какая строка добавлена и сколько стало (вид подсвечивает её на 600 мс, «×2» мигает при повторном скане) ──────────
    // Строку статуса «Товар добавлен.» вид (волна В7) убирает, поставив AddFlashUiReady = true; пока этого нет, надпись остаётся, как раньше.

    /// <summary>Вид показывает подсветку добавленной строки и сам поставит true; тогда надпись «Товар добавлен.» не пишется.</summary>
    public bool AddFlashUiReady { get; set; }

    /// <summary>Id строки чека, которую только что добавили или у которой выросло количество.</summary>
    public string? LastAddedItemId { get; private set; }

    /// <summary>Это повторный скан того же товара (строка уже была, количество выросло) — «×N» мигает.</summary>
    public bool LastAddedWasRepeat { get; private set; }

    /// <summary>Количество в добавленной строке после добавления.</summary>
    public double LastAddedQuantity { get; private set; }

    /// <summary>Растёт при каждом добавлении (в том числе повторном скане той же строки) — вид по нему запускает подсветку.</summary>
    public int AddFlashVersion { get; private set; }

    private Dictionary<string, double> SnapshotQuantities()
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var item in _cart.Items)
            if (!string.IsNullOrEmpty(item.Id))
                map[item.Id!] = item.Quantity;
        return map;
    }

    private void AfterProductAdded(Dictionary<string, double> before)
    {
        string? addedId = null;
        var repeat = false;
        var qty = 0.0;
        foreach (var item in _cart.Items)
        {
            if (string.IsNullOrEmpty(item.Id))
                continue;
            if (!before.TryGetValue(item.Id!, out var old))
            {
                addedId = item.Id;
                repeat = false;
                qty = item.Quantity;
            }
            else if (Math.Abs(old - item.Quantity) > 1e-9)
            {
                addedId = item.Id;
                repeat = true;
                qty = item.Quantity;
                break;
            }
        }
        LastAddedItemId = addedId;
        LastAddedWasRepeat = repeat;
        LastAddedQuantity = qty;
        AddFlashVersion++;
        OnPropertyChanged(nameof(LastAddedItemId));
        OnPropertyChanged(nameof(LastAddedWasRepeat));
        OnPropertyChanged(nameof(LastAddedQuantity));
        OnPropertyChanged(nameof(AddFlashVersion));
        if (!AddFlashUiReady)
            CartMessage = Tr.T("Товар добавлен.", "Товар кошулду.", "Product added.", "Ürün eklendi.", "Mahsulot qo'shildi.");
    }

    /// <summary>2026-10-27 (ревью Ф-3): идёт оплата — сканы только копятся. Телефон-сканер в это время получает «busy», а не «added»,
    /// чтобы товар не ушёл в чек следующего покупателя.</summary>
    public bool IsScanQueueHeld => _scanGate.IsHeld;

    private bool CanAddByBarcode() => !string.IsNullOrWhiteSpace(BarcodeInput);

    private void SubmitBarcodeInput()
    {
        var text = BarcodeInput;
        BarcodeInput = "";
        EnqueueBarcode(text);
    }

    /// <summary>2026-11-27 (вечер): отсканирован QR-бейдж кассира (строка — секрет, не показывать и не писать в журнал).</summary>
    public event Action<string>? CashierBadgeScanned;

    /// <summary>Скан в очередь добавления (поле ввода, «Добавить», сервис сканера).</summary>
    public void EnqueueBarcode(string? barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            return;

        // 2026-11-27: QR-бейдж кассира на открытой кассе — не товар: в чек и в поиск не идёт, в журнал не пишется (код бейджа — ключ входа).
        if (CashierBadgeCode.LooksLikeBadge(barcode))
        {
            // 2026-11-27 (вечер): окно кассы спрашивает «Сменить кассира на …?» (MainWindow.OnCashierBadgeScanned); без окна — только подсказка.
            if (CashierBadgeScanned is { } onBadge)
            {
                onBadge(barcode.Trim());
                return;
            }
            CartMessage = Tr.T("Это QR-бейдж кассира — по нему входят на экране входа. Чтобы сменить кассира: ☰ → «Сменить кассира».",
                "Бул кассирдин QR-бейджи — аны менен кирүү экранында киришет. Кассирди алмаштыруу үчүн: ☰ → «Кассирди алмаштыруу».",
                "This is a cashier QR badge — it is used on the sign-in screen. To switch cashier: ☰ → “Switch cashier”.",
                "Bu bir kasiyer QR rozeti — giriş ekranında kullanılır. Kasiyeri değiştirmek için: ☰ → «Kasiyer değiştir».",
                "Bu kassirning QR-beydji — u bilan kirish ekranida kiriladi. Kassirni almashtirish uchun: ☰ → «Kassirni almashtirish».");
            return;
        }

        if (_scanGate.Enqueue(barcode.Trim()))
            _ = ProcessScanQueueAsync();
        else if (_shiftClosing)
            CartMessage = Tr.T("Идёт закрытие смены — товар добавится сразу после него.", "Смена жабылып жатат — товар андан кийин эле кошулат.",
                "The shift is closing — the item will be added right after.", "Vardiya kapanıyor — ürün hemen ardından eklenecek.",
                "Smena yopilmoqda — mahsulot undan keyin qo'shiladi.");
    }

    private async Task ProcessScanQueueAsync()
    {
        while (_scanGate.TryTakeNext(out var next))
            await AddByBarcodeAsync(next).ConfigureAwait(true);
    }

    /// <summary>2026-09-28, срочно (живая проверка владельца): весы TM-30F печатают этикетку с
    /// префиксом 21 и СУММОЙ в штрихкоде (2101003013207 = «Алма» 0,220 кг × 60 = 13,20), а режим
    /// компании с сервера «по весу» — касса читала 01320 как 1,320 кг и брала 79,20. Ручная
    /// настройка в окне TM-30F оказалась незаметной. Теперь при ПЕРВОМ скане этикетки с
    /// нестандартным префиксом (не 20 и не 25) касса один раз спрашивает, что напечатано, показывает
    /// оба варианта в деньгах и запоминает ответ для этого префикса на этом компьютере.</summary>
    private async Task<WeightBarcodeParseResult> ConfirmWeightBarcodeKindAsync(
        string barcode, WeightBarcodeParseResult weighted, CatalogProductTileVm product)
    {
        var code = barcode.Trim();
        var prefix = code[..2];
        if (prefix is "20" or "25")
            return weighted;
        var prefs = UserPreferences.Instance;
        var amountSet = UserPreferences.ParseAmountPrefixes(prefs.ScaleAmountPrefixes);
        var weightSet = UserPreferences.ParseAmountPrefixes(prefs.ScaleWeightPrefixes);
        if (amountSet.Contains(prefix) || weightSet.Contains(prefix))
            return weighted;

        var useCodeLayout = string.Equals(WeightBarcodeParser.Layout, "code", StringComparison.OrdinalIgnoreCase);
        if (!int.TryParse(useCodeLayout ? code.Substring(8, 4) : code.Substring(7, 5), out var raw) || raw <= 0)
            return weighted;
        var price = LocalCartService.ParsePrice(product.PriceLine);
        var asWeight = new WeightBarcodeParseResult(weighted.ProductCode, raw / 1000.0, WeightBarcodeValueKind.Weight);
        var amountValue = WeightBarcodeParser.AmountFromRaw(raw, WeightBarcodeParser.AmountUnit);
        var asAmount = new WeightBarcodeParseResult(weighted.ProductCode, amountValue, WeightBarcodeValueKind.Amount);
        var inv = CultureInfo.InvariantCulture;
        var wKg = asWeight.Value.ToString("0.000", inv);
        var wSum = (asWeight.Value * price).ToString("0.00", inv);
        var aSum = asAmount.Value.ToString("0.00", inv);
        var aKg = price > 0 ? asAmount.ResolveWeightKg(price).ToString("0.000", inv) : "?";
        var name = product.Title;

        // 2026-10-22 (модалки, пакет 1): кнопки — сами ответы: «Сумма … сом» (главная) и «Вес … кг» (вторая; Esc и ✕ — тоже
        // «вес», как прежнее «Нет»). Текст больше не называет кнопки «Да» / «Нет». Смысл ответов и запоминание — прежние.
        // 2026-11-11: правила штрихкода задаются в программе владельца и едут в кассы через облако — подсказка «где поменять» ведёт туда.
        var isAmount = await _prompts.ConfirmAsync(Tr.T(
            $"Этикетка весов с префиксом {prefix} ({name}). Что напечатано на этикетке — сумма или вес?\n\nСумма: {aSum} сом (вес {aKg} кг)\nВес: {wKg} кг (сумма {wSum} сом)\n\nСверьте с этикеткой. Ответ запомнится для префикса {prefix}; поменять — в программе владельца: Товары → Весы.",
            $"{prefix} префикстүү тараза этикеткасы ({name}). Этикеткада эмне басылган — сумма же салмак?\n\nСумма: {aSum} сом (салмагы {aKg} кг)\nСалмак: {wKg} кг (суммасы {wSum} сом)\n\nЭтикетка менен салыштырыңыз. Жооп {prefix} префикси үчүн эсте калат; өзгөртүү — ээсинин программасында: Товарлар → Тараза.",
            $"Scale label with prefix {prefix} ({name}). What is printed on the label — total or weight?\n\nTotal: {aSum} som (weight {aKg} kg)\nWeight: {wKg} kg (total {wSum} som)\n\nCompare with the label. The answer is remembered for prefix {prefix}; change it in the owner's program: Products → Scales.",
            $"{prefix} önekli terazi etiketi ({name}). Etikette ne basılı — tutar mı ağırlık mı?\n\nTutar: {aSum} som (ağırlık {aKg} kg)\nAğırlık: {wKg} kg (tutar {wSum} som)\n\nEtiketle karşılaştırın. Cevap {prefix} öneki için hatırlanır; değiştirmek için işletme sahibi programında: Ürünler → Tartılar.",
            $"{prefix} prefiksli tarozi yorlig'i ({name}). Yorliqda nima bosilgan — summa yoki vazn?\n\nSumma: {aSum} so'm (vazn {aKg} kg)\nVazn: {wKg} kg (summa {wSum} so'm)\n\nYorliq bilan solishtiring. Javob {prefix} prefiksi uchun eslab qolinadi; o'zgartirish — egasi dasturida: Mahsulotlar → Tarozilar."),
            Tr.T($"Сумма {aSum} сом", $"Суммасы {aSum} сом", $"Total {aSum} som", $"Tutar {aSum} som", $"Summa {aSum} so'm"),
            Tr.T($"Вес {wKg} кг", $"Салмак {wKg} кг", $"Weight {wKg} kg", $"Ağırlık {wKg} kg", $"Vazn {wKg} kg")).ConfigureAwait(true);

        if (isAmount)
        {
            amountSet.Add(prefix);
            weightSet.Remove(prefix);
        }
        else
        {
            weightSet.Add(prefix);
            amountSet.Remove(prefix);
        }
        prefs.ScaleAmountPrefixes = string.Join(",", amountSet.OrderBy(p => p, StringComparer.Ordinal));
        prefs.ScaleWeightPrefixes = string.Join(",", weightSet.OrderBy(p => p, StringComparer.Ordinal));
        WeightBarcodeParser.AmountPrefixes = amountSet;
        // 2026-09-28: и правило «вес» — парсер теперь учитывает его сам (WeightPrefixes), даже
        // если режим компании прочёл бы этот префикс как сумму (Настройки → Весы → «Штрих-код»).
        WeightBarcodeParser.WeightPrefixes = weightSet;
        prefs.SaveToDisk();
        PosLogger.Log($"[SCALE] prefix {prefix} confirmed as {(isAmount ? "amount" : "weight")} by cashier", "CART");
        return isAmount ? asAmount : asWeight;
    }

    /// <summary>2026-11-05: цифры значения (5 или 4) из весового штрихкода по раскладке компании.</summary>
    private static bool TryReadLabelRaw(string barcode, out int raw)
    {
        raw = 0;
        var code = barcode.Trim();
        if (code.Length != 13)
            return false;
        var useCodeLayout = string.Equals(WeightBarcodeParser.Layout, "code", StringComparison.OrdinalIgnoreCase);
        return int.TryParse(useCodeLayout ? code.Substring(8, 4) : code.Substring(7, 5), out raw) && raw > 0;
    }

    /// <summary>2026-11-05, срочный хотфикс (весы TM-30F у клиента: 2500001768001 = «Банан» 3,840 кг × 200 = 768,00 сом, цифры 76800 — тыйыны):
    /// у компании на сервере стояло «som», касса читала 76 800 сом и вес 384 кг. Защита перед добавлением весового товара по этикетке:
    /// (1) режим «сумма», цена известна, при текущей единице вес больше 600 кг, а при другой — реальный → один раз спрашиваем
    /// «Исправить единицу суммы?» (Да — запоминается на этой кассе навсегда, важнее сайта); товар не найден или режим «вес» — не угадываем;
    /// (2) вес всё равно больше 600 кг → предупреждение «проверьте этикетку/единицу суммы»: «Всё равно добавить» / «Отмена» (по умолчанию не добавлять).
    /// Возвращает исправленный разбор либо null — товар не добавлять.</summary>
    private async Task<WeightBarcodeParseResult?> GuardWeightBarcodeAsync(string barcode, WeightBarcodeParseResult weighted, CatalogProductTileVm product)
    {
        var price = LocalCartService.ParsePrice(product.PriceLine);
        var weightKg = weighted.ResolveWeightKg(price);
        if (!WeightBarcodeParser.IsUnrealisticLabel(weighted, weightKg))
        {
            // 2026-11-06 (жалоба «у Rongta не видит суммы больше 999»): поле суммы на этикетке заполнено до предела (все девятки) — весы не вместили настоящую сумму.
            // Вместо молчаливой продажи на предельную сумму — понятное сообщение; «Всё равно добавить» оставляет прежнее поведение.
            if (weighted.Kind == WeightBarcodeValueKind.Amount && WeightBarcodeParser.IsAmountFieldFull(barcode))
            {
                var proceed = await _prompts.ConfirmAsync(RongtaBarcodeFormat.AmountFieldFullMessage(weighted.Value),
                    Tr.T("Всё равно добавить", "Баары бир кошуу", "Add anyway", "Yine de ekle", "Baribir qo'shish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true);
                if (!proceed)
                {
                    PosLogger.Log($"[SCALE] label {barcode}: amount field is full ({weighted.Value:0.00}), rejected by cashier", "CART");
                    return null;
                }
            }
            return weighted;
        }

        var inv = CultureInfo.InvariantCulture;
        var name = product.Title;
        if (weighted.Kind == WeightBarcodeValueKind.Amount && price > 0 && TryReadLabelRaw(barcode, out var raw)
            && WeightBarcodeParser.SuggestAmountUnit(raw, price, WeightBarcodeParser.AmountUnit) is { } other)
        {
            var fixedAmount = WeightBarcodeParser.AmountFromRaw(raw, other);
            var fixedKg = new WeightBarcodeParseResult(weighted.ProductCode, fixedAmount, WeightBarcodeValueKind.Amount).ResolveWeightKg(price);
            var amountNow = weighted.Value.ToString("0.##", inv);
            var kgNow = weightKg.ToString("0.###", inv);
            var sumNew = fixedAmount.ToString("0.00", inv);
            var kgNew = fixedKg.ToString("0.###", inv);
            var tiyin = other == WeightBarcodeParser.UnitTiyin;
            var fix = await _prompts.ConfirmAsync(Tr.T(
                $"«{name}»: по этикетке выходит {amountNow} сом и вес {kgNow} кг — так не бывает.\n\nЕсли цифры на этикетке {(tiyin ? "в тыйынах" : "в сомах")}, это {sumNew} сом и {kgNew} кг. Исправить единицу суммы на {(tiyin ? "тыйыны" : "сомы")}? Запомнится на этой кассе (важнее настройки сайта).",
                $"«{name}»: этикетка боюнча {amountNow} сом жана салмагы {kgNow} кг чыгат — мындай болбойт.\n\nЭгер этикеткадагы сандар {(tiyin ? "тыйын менен" : "сом менен")} болсо, бул {sumNew} сом жана {kgNew} кг. Сумманын бирдигин {(tiyin ? "тыйынга" : "сомго")} оңдойбузбу? Ушул кассада эстеп калат (сайттын жөндөөсүнөн маанилүү).",
                $"“{name}”: the label gives {amountNow} som and {kgNow} kg — that cannot be right.\n\nIf the label digits are in {(tiyin ? "tiyin" : "som")}, it is {sumNew} som and {kgNew} kg. Change the amount unit to {(tiyin ? "tiyin" : "som")}? It is remembered on this till (overrides the website setting).",
                $"«{name}»: etikete göre {amountNow} som ve {kgNow} kg çıkıyor — bu olamaz.\n\nEtiketteki haneler {(tiyin ? "tiyin" : "som")} ise, bu {sumNew} som ve {kgNew} kg eder. Tutar birimi {(tiyin ? "tiyin" : "som")} olarak düzeltilsin mi? Bu kasada hatırlanır (site ayarından önemlidir).",
                $"«{name}»: yorliq bo'yicha {amountNow} so'm va {kgNow} kg chiqadi — bunday bo'lmaydi.\n\nAgar yorliqdagi raqamlar {(tiyin ? "tiyinda" : "so'mda")} bo'lsa, bu {sumNew} so'm va {kgNew} kg. Summa birligi {(tiyin ? "tiyin" : "so'm")}ga to'g'rilansinmi? Shu kassada eslab qolinadi (sayt sozlamasidan ustun)."),
                Tr.T($"Да, {(tiyin ? "в тыйынах" : "в сомах")}", $"Ооба, {(tiyin ? "тыйын менен" : "сом менен")}", $"Yes, in {(tiyin ? "tiyin" : "som")}", $"Evet, {(tiyin ? "tiyin" : "som")}", $"Ha, {(tiyin ? "tiyinda" : "so'mda")}"),
                Tr.T("Нет, не менять", "Жок, өзгөртпөө", "No, keep it", "Hayır, değiştirme", "Yo'q, o'zgartirmaslik")).ConfigureAwait(true);
            if (fix)
            {
                UserPreferences.Instance.SetLocalScaleAmountUnit(other);
                PosLogger.Log($"[SCALE] amount unit fixed to {other} on this till (was {(tiyin ? "som" : "tiyin")}; label {barcode}, price {price})", "CART");
                return new WeightBarcodeParseResult(weighted.ProductCode, fixedAmount, WeightBarcodeValueKind.Amount);
            }
        }

        var kgText = weightKg.ToString("0.###", inv);
        var add = await _prompts.ConfirmAsync(Tr.T(
            $"Вес {kgText} кг — проверьте этикетку и единицу суммы (Настройки → Весы → «Настроить по этикетке»). Товар «{name}» нереально тяжёлый для одной этикетки.",
            $"Салмагы {kgText} кг — этикетканы жана сумманын бирдигин текшериңиз (Жөндөөлөр → Таразалар → «Этикетка боюнча жөндөө»). «{name}» бир этикетка үчүн өтө оор.",
            $"Weight {kgText} kg — check the label and the amount unit (Settings → Scales → “Set up from a label”). “{name}” is unrealistically heavy for one label.",
            $"Ağırlık {kgText} kg — etiketi ve tutar birimini kontrol edin (Ayarlar → Teraziler → «Etiketten ayarla»). «{name}» tek etiket için gerçekçi olmayacak kadar ağır.",
            $"Vazn {kgText} kg — yorliq va summa birligini tekshiring (Sozlamalar → Tarozilar → «Yorliq bo'yicha sozlash»). «{name}» bitta yorliq uchun haddan tashqari og'ir."),
            Tr.T("Всё равно добавить", "Баары бир кошуу", "Add anyway", "Yine de ekle", "Baribir qo'shish"),
            Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true);
        if (!add)
        {
            PosLogger.Log($"[SCALE] label {barcode}: weight {kgText} kg rejected by cashier", "CART");
            return null;
        }
        return weighted;
    }

    private async Task AddByBarcodeAsync(string barcode)
    {
        // 2026-11-13 (Н-2, одно поле ввода): «3*код», «1,5*код» — количество перед кодом; «3*» отдельно — количество для следующего скана.
        // Количество кладётся в то же поле «Количество», из которого его берёт обычное добавление (правила дробных единиц и остатка — те же).
        string? prefixQuantityText = null;
        if (ScanQuantityPrefix.TryParse(barcode, out var prefixQuantity, out var prefixRest))
        {
            var text = ScanQuantityPrefix.QuantityText(prefixQuantity);
            if (prefixRest.Length == 0)
            {
                await RunOnUiThreadAsync(() =>
                {
                    ManualQuantity = text;
                    CartMessage = Tr.T($"Количество {text} — отсканируйте товар (Esc — отмена).", $"Саны {text} — товарды сканерлеңиз (Esc — жокко чыгаруу).",
                        $"Quantity {text} — scan the product (Esc to cancel).", $"Miktar {text} — ürünü okutun (Esc — iptal).", $"Miqdor {text} — mahsulotni skanerlang (Esc — bekor qilish).");
                }).ConfigureAwait(false);
                return;
            }
            prefixQuantityText = text;
            barcode = prefixRest;
            await RunOnUiThreadAsync(() => ManualQuantity = text).ConfigureAwait(false);
        }
        // 2026-11-28 (аудит штрихкодов): код без управляющих символов (GS, STX/ETX сканера) и без пробелов внутри цифрового кода («4870 2025 21261» набран руками или вставлен
        // из накладной) — как на складе (ProductCodeLookup.Normalize). Раньше такой код не находился, а «Добавить товар» заводил карточку со штрихкодом с пробелами.
        // Буквенные коды (QR клиента NURCRM…, Code 128 с пробелами) не меняются, кроме краёв.
        var normalizedBarcode = ProductCodeLookup.Normalize(barcode);
        if (normalizedBarcode.Length > 0)
            barcode = normalizedBarcode;
        var quantityBeforeScan = ManualQuantity;
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(false);
        ScanInProgress = true; // 2026-12-17 («Аптека»): скан добавляет сразу, без окна «таблетка / блистер / упаковка»
        try
        {
            // 2026-12-10: скидочный купон (NMC + 10 знаков) — раньше QR клиента и поиска товара; в журнал код не пишется (только маска).
            if (CouponCode.TryParse(barcode, out var scannedCoupon))
            {
                await HandleCouponScanAsync(scannedCoupon).ConfigureAwait(true);
                return;
            }

            // 2026-10-04, ТЗ разработчика NurCRM: QR клиента «NURCRM» + 12 цифр телефона проверяем ПЕРВЫМ,
            // до товара и весового кода. Только строки с префиксом NURCRM — обычные штрихкоды идут дальше как
            // были. Раньше строки журнала ниже: полный номер клиента в журнал не пишем (там будет маска).
            if (ClientQrCode.TryParse(barcode, out var clientQr))
            {
                await HandleClientQrAsync(clientQr!).ConfigureAwait(true);
                return;
            }

            // 2026-09-15, диагностика живой жалобы ("штрих-М не читает") — снять после того как
            // разберёмся с реальным примером кода весов Штрих-М: без этой строки не видно, что
            // именно пришло со сканера и на каком именно шаге код не распознался.
            PosLogger.Log(
                $"[DEBUG] Barcode scanned: '{barcode}' (len={barcode.Length}), " +
                $"weightLayout={WeightBarcodeParser.Layout}, weightMode={WeightBarcodeParser.Mode}",
                "CART");
            // 2026-09-30: префиксы весов с прямой отправкой (Rongta — сумма в этикетке), в т.ч. записанные
            // программой владельца на этом компьютере.
            ScaleLabelCodeRegistry.ApplySharedAmountPrefixes();

            // Прямое совпадение по каталогу проверяем ПЕРВЫМ: у любого настоящего EAN-13
            // штрих-кода, начинающегося с "2", контрольная сумма технически валидна (это
            // свойство всех корректно сгенерированных штрих-кодов, не только весовых), поэтому
            // если сначала пробовать распознать код как весовой, обычные товары с барcode,
            // начинающимся на "2", никогда не находились бы — попытка декодировать вес
            // "успешно" срабатывала бы раньше, чем прямой поиск. Весовые же коды с весов
            // никогда не совпадают ни с одним товаром напрямую (каждое взвешивание уникально),
            // так что они всё равно корректно попадут в ветку ниже.
            // 2026-11-13 (ответ Умара 13.11, строймаркет): штрихкод упаковки товара (sale_units[].barcode) — строка в УПАКОВКАХ по цене упаковки; проверяется раньше прочего:
            // у упаковки свой код, а у основного товара его нет среди штрихкодов. Код, совпавший с основным штрихкодом товара, упаковкой не считается.
            if (ProductSaleUnits.FindByBarcode(barcode) is { } saleUnitHit
                && _catalogLookup?.Invoke(saleUnitHit.ProductId) is { } saleUnitProduct
                && !string.Equals(saleUnitProduct.Barcode?.Trim(), barcode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                await AddScannedSaleUnitAsync(saleUnitProduct, saleUnitHit.Unit).ConfigureAwait(true);
                return;
            }

            var product = _catalogLookup?.Invoke(barcode);

            if (product != null)
            {
                // 2026-11-12 (ХМ3, ТЗ хозмаг): скан коробки (доп. штрихкод с количеством N) в «Хозтоварах» при включённой галочке добавляет N базовых единиц
                // одной строкой, повтор — ещё N. Иначе (другая сфера, галочка выкл, N ≤ 1) — как раньше: +1 и имя варианта.
                if (PackScanRules.Find(product, barcode, out var packQuantity) is { } packVariant)
                {
                    await AddScannedPackAsync(product, packVariant, packQuantity).ConfigureAwait(true);
                    return;
                }

                await AddFoundCatalogProductAsync(product, ResolveVariantLineName(product, barcode)).ConfigureAwait(true);
                return;
            }

            // 2026-10-06, исследование «Кассы для одежды» (О-01): штрихкод размера (этикетка «Платье — 44, Красный»)
            // — сразу этот размер, без окна выбора. Справочник ведёт касса (VariantBarcodeIndex): сервер такой
            // штрихкод пока не находит. Проверяется до весового кода: внутренние штрихкоды размеров тоже бывают на «2».
            if (MarketSpheres.IsClothing && VariantBarcodeIndex.Find(barcode) is { } variantHit)
            {
                var variantProduct = CatalogCacheService.Products.FirstOrDefault(p =>
                    string.Equals(p.Id, variantHit.ProductId, StringComparison.OrdinalIgnoreCase));
                if (variantProduct != null)
                {
                    PosLogger.Log($"[DEBUG] Barcode is a size/color label: product {variantHit.ProductId}, variant {variantHit.Variant.Id}.", "CART");
                    _scannedVariant = (variantHit.ProductId, variantHit.Variant);
                    await AddFoundCatalogProductAsync(variantProduct).ConfigureAwait(true);
                    _scannedVariant = null;
                    return;
                }
            }

            // 2026-12-04 (владелец: «добавь возможность добавить плу весовых товаров в штрих коды»): ценник кассы с PLU весового товара (29 + PLU + 00000). Веса и суммы
            // в нём нет — товар добавляется обычным путём, окно взвешивания спрашивает или берёт вес. Товара с таким PLU нет — дальше как для любого незнакомого кода.
            if (PluShelfBarcode.TryParse(barcode, out var shelfPlu))
            {
                var shelfProduct = PluLabels.FindWeighed(shelfPlu, CatalogCacheService.Products, out var shelfAmbiguous);
                if (shelfAmbiguous)
                {
                    PosLogger.Log($"[SCALE] shelf tag {barcode}: PLU {shelfPlu} belongs to several weighed products — not added", "CART");
                    await RunOnUiThreadAsync(() => _prompts.ShowWarning(PluLabels.Duplicate(shelfPlu))).ConfigureAwait(false);
                    return;
                }
                // Ценник напечатан до смены PLU: номер освободился или перешёл другому товару — те же вопросы, что для этикетки весов.
                if (ScalePluHistory.CheckLabel(shelfPlu.ToString("00000", CultureInfo.InvariantCulture), shelfProduct) is { } staleTag)
                {
                    if (staleTag.Kind == ScalePluHistory.LabelProblemKind.Freed)
                    {
                        await RunOnUiThreadAsync(() => _prompts.ShowWarning(staleTag.Message)).ConfigureAwait(false);
                        return;
                    }
                    // 2026-12-20: выбор из двух товаров по названию (раньше одна кнопка «Добавить» добавляла НОВЫЙ товар номера).
                    var tagPick = await ChooseStaleLabelProductAsync(staleTag, shelfProduct).ConfigureAwait(true);
                    if (tagPick is null)
                        return;
                    if (ReferenceEquals(tagPick, shelfProduct))
                        ScalePluHistory.Accept(staleTag);
                    shelfProduct = tagPick;
                }
                if (shelfProduct != null)
                {
                    PosLogger.Log($"[DEBUG] Barcode is a PLU shelf tag: PLU {shelfPlu}, product {shelfProduct.Id}.", "CART");
                    await AddFoundCatalogProductAsync(shelfProduct).ConfigureAwait(true);
                    return;
                }
            }

            // Штрих-код весов (Штрих-М и совместимые) несёт вес прямо в самом коде — обычным
            // поиском по штрих-коду товар так не найти, код на каждое взвешивание уникален.
            // 2026-10-06 (Р-08, магазин одежды): в сфере «Одежда» весовых этикеток обычно нет, а внутренние
            // штрихкоды одежды начинаются на «2» — незнакомый код на «2» открывал «сумма или вес?». Там весовой
            // код разбираем, только если кассир явно настроил этот префикс (Настройки → Весы → «Штрих-код»).
            if (WeightBarcodeAllowedHere(barcode) && WeightBarcodeParser.TryParse(barcode, out var weighted))
            {
                PosLogger.Log(
                    $"[DEBUG] Barcode parsed as weight/amount code: productCode={weighted.ProductCode}, kind={weighted.Kind}",
                    "CART");
                var weighedProduct = LocalCartService.FindByEmbeddedCode(weighted.ProductCode);
                // 2026-11-13 (сервер «ev1311»: архив освобождает PLU, возврат даёт новый): этикетка со старым PLU не должна молча продать другой товар.
                // PLU свободен — понятное сообщение вместо «не найден»; PLU уже у другого товара — спросить кассира (подтверждение помнится до перезапуска).
                if (ScalePluHistory.CheckLabel(weighted.ProductCode, weighedProduct) is { } staleLabel)
                {
                    if (staleLabel.Kind == ScalePluHistory.LabelProblemKind.Freed)
                    {
                        PosLogger.Log($"[SCALE] label {barcode}: old PLU {weighted.ProductCode} is free — not added", "CART");
                        await RunOnUiThreadAsync(() => _prompts.ShowWarning(staleLabel.Message)).ConfigureAwait(false);
                        return;
                    }

                    // 2026-12-20 (фото с кассы клиента 1.18.12): окно называет оба товара, кнопки — «Добавить «прежний»» (первой: этикетку со старым номером печатали весы
                    // со старым списком), «Добавить «нынешний»» и «Отмена»; Enter — «Отмена». Раньше единственная кнопка «Добавить» добавляла нынешний товар номера.
                    var labelPick = await ChooseStaleLabelProductAsync(staleLabel, weighedProduct).ConfigureAwait(true);
                    if (labelPick is null)
                    {
                        PosLogger.Log($"[SCALE] label {barcode}: old PLU {weighted.ProductCode} now belongs to another product — rejected by cashier", "CART");
                        return;
                    }
                    if (ReferenceEquals(labelPick, weighedProduct))
                        ScalePluHistory.Accept(staleLabel); // нынешний товар номера — до перезапуска не спрашивать снова
                    else
                        PosLogger.Log($"[SCALE] label {barcode}: old PLU {weighted.ProductCode} — cashier chose the previous product {labelPick.Id}", "CART");
                    weighedProduct = labelPick;
                }
                if (weighedProduct is null)
                {
                    // 2026-11-28 (аудит штрихкодов): обычный штрихкод на «20…29» с верной контрольной цифрой (внутренние коды 1С и других программ, коды магазина) у товара,
                    // которого ещё нет в базе кассы (заведён на сайте/другой кассе минуту назад), разбирался как этикетка весов и давал «Весовой товар с PLU N не найден» —
                    // сервер не спрашивали, и товар нельзя было ни продать, ни завести. Если префикс НЕ настроен у магазина как префикс весов, сначала спрашиваем сервер по
                    // этому коду (как для любого незнакомого кода); не нашёлся — прежнее сообщение про PLU. Настроенный префикс весов — сразу сообщение (без задержки).
                    if (!ProductCodeLookup.ScalePrefixConfigured(barcode))
                    {
                        var asRegular = await TryFindProductOnServerAsync(barcode).ConfigureAwait(true);
                        if (asRegular.Product is { } regularProduct)
                        {
                            PosLogger.Log($"[DEBUG] Barcode '{barcode}' looked like a scale label (no PLU match) but is a regular product on the server: {regularProduct.Id}.", "CART");
                            await AddFoundCatalogProductAsync(regularProduct, ResolveVariantLineName(regularProduct, barcode)).ConfigureAwait(true);
                            return;
                        }
                    }
                    // 2026-11-06 (весы РС-200, ТЗ Умара): для весовой этикетки — «Весовой товар с PLU N не найден. Проверьте PLU товара в NurCRM».
                    await RunOnUiThreadAsync(() => _prompts.ShowWarning(ScanMessages.WeightPluNotFound(weighted.ProductCode))).ConfigureAwait(false);
                    return;
                }

                weighted = await ConfirmWeightBarcodeKindAsync(barcode, weighted, weighedProduct).ConfigureAwait(true);
                // 2026-11-05: защита от «384 кг» (неверная единица суммы) — исправить единицу / добавить всё равно / отмена.
                var guarded = await GuardWeightBarcodeAsync(barcode, weighted, weighedProduct).ConfigureAwait(true);
                if (guarded is null)
                    return;
                weighted = guarded;
                var weightKg = weighted.ResolveWeightKg(LocalCartService.ParsePrice(weighedProduct.PriceLine));
                if (_addWeighedProductWithKnownWeight != null)
                {
                    await _addWeighedProductWithKnownWeight(weighedProduct, weightKg).ConfigureAwait(true);
                    // 2026-10-27 (ревью денег, К-4): на этикетке напечатана СУММА — строку помечаем: сверка цен перед оплатой не должна превратить
                    // 91 сом с этикетки в 101 (меняется цена, а вес восстановлен по прежней).
                    if (weighted.Kind == WeightBarcodeValueKind.Amount && weighted.Value > 0)
                        ReceiptSnapshotCartEditor.MarkLabelAmountLine(_cart, weighedProduct.Id, weighted.Value);
                }
                return;
            }

            // 2026-11-06 (весы РС-200, ТЗ Умара): этикетка весов с неверной контрольной цифрой — сканер считал её с ошибкой. Не идём в серверный поиск и не предлагаем «Добавить на склад»:
            // предупреждение «отсканируйте ещё раз», кассир остаётся в поле сканирования.
            if (WeightBarcodeParser.IsCustomLabelWithBadCheckDigit(barcode))
            {
                PosLogger.Log("[DEBUG] Barcode looks like a scale label with a bad EAN-13 check digit — rescan requested.", "CART");
                await RunOnUiThreadAsync(() => _prompts.ShowWarning(ScanMessages.BadScan)).ConfigureAwait(false);
                return;
            }

            PosLogger.Log("[DEBUG] Barcode not in catalog and not a valid weight/amount code.", "CART");

            // 2026-09-17: локальный кэш мог ещё не досинхронизироваться с сайтом (товар
            // добавили/поменяли на сайте только что) — прежде чем сказать кассиру "не найдено",
            // быстро спрашиваем сервер напрямую по этому штрих-коду.
            var serverLookup = await TryFindProductOnServerAsync(barcode).ConfigureAwait(true);
            if (serverLookup.Product is { } serverProduct)
            {
                await AddFoundCatalogProductAsync(serverProduct, ResolveVariantLineName(serverProduct, barcode)).ConfigureAwait(true);
                return;
            }

            if (serverLookup.Unavailable)
            {
                await RunOnUiThreadAsync(() => _prompts.ShowWarning(Tr.T(
                    "Не удалось проверить штрихкод на сервере. Проверьте связь и повторите сканирование; создание нового товара пока недоступно.",
                    "Штрихкодду серверден текшерүү мүмкүн болгон жок. Байланышты текшерип, кайра сканерлеңиз; азырынча жаңы товар түзүү жеткиликсиз.",
                    "The barcode could not be verified with the server. Check the connection and scan again; creating a new product is unavailable for now.",
                    "Barkod sunucuda doğrulanamadı. Bağlantıyı kontrol edip tekrar tarayın; şu anda yeni ürün oluşturma kullanılamıyor.",
                    "Shtrix-kodni serverda tekshirib bo'lmadi. Ulanishni tekshirib qayta skanerlang; hozircha yangi mahsulot yaratib bo'lmaydi."))).ConfigureAwait(false);
                return;
            }

            // 2026-11-11 (разбор «Кыргызстанские штрихкоды», п. 9): обычный EAN-13/EAN-8 с неверной контрольной цифрой — скорее всего ошибка чтения:
            // сначала «Проверьте штрихкод… отсканируйте ещё раз» (кнопка «Всё равно добавить» ведёт к обычному «Добавить товар»).
            if (!await ScanMessages.ConfirmUnknownCodeAsync(_prompts, barcode).ConfigureAwait(true))
                return;

            if (_onBarcodeNotFound != null && !TrainingMode.IsActive) // 2026-11-13 (Н-1): в учебном режиме новый товар не заводим — только сообщение ниже
            {
                // Неизвестный штрих-код (2026-09-07): вместо голого предупреждения — предложить
                // добавить товар на склад (карточка с подставленным кодом) или пропустить.
                await _onBarcodeNotFound(barcode).ConfigureAwait(true);
                return;
            }

            await RunOnUiThreadAsync(() =>
                _prompts.ShowWarning(Tr.T("Товар не найден в каталоге.", "Товар каталогдон табылган жок.", "Product not found in the catalog.", "Ürün katalogda bulunamadı.", "Mahsulot katalogda topilmadi."))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART barcode add failed: {ex}", "CART");
            await RunOnUiThreadAsync(() =>
                _prompts.ShowError(Tr.T("Ошибка добавления товара.", "Товарды кошууда ката кетти.", "Error adding the product.", "Ürün eklenirken hata oluştu.", "Mahsulotni qo'shishda xato."))).ConfigureAwait(false);
        }
        finally
        {
            // 2026-11-13 (Н-2): количество из «N*» не было использовано (весовая этикетка — вес в самом коде; товар не найден) — не оставляем его следующему товару.
            if (quantityBeforeScan != "1" && ManualQuantity == quantityBeforeScan && (prefixQuantityText is not null || ScanQuantityPrefix.LooksLikeScaleLabel(barcode)))
            {
                // 2026-12-04: в ценнике с PLU веса нет — сообщения «вес взят из штрихкода» для него не бывает.
                var scaleLabel = ScanQuantityPrefix.LooksLikeScaleLabel(barcode) && !PluShelfBarcode.TryParse(barcode, out _);
                await RunOnUiThreadAsync(() =>
                {
                    ManualQuantity = "1";
                    if (scaleLabel)
                        CartMessage = Tr.T("Весовая этикетка: вес взят из штрихкода, количество перед «*» не применено.",
                            "Салмак этикеткасы: салмак штрихкоддон алынды, «*» алдындагы сан колдонулган жок.",
                            "Scale label: the weight comes from the barcode, the quantity before “*” was not applied.",
                            "Terazi etiketi: ağırlık barkoddan alındı, «*» önündeki miktar uygulanmadı.",
                            "Tarozi yorlig'i: vazn shtrix-koddan olindi, «*» oldidagi miqdor qo'llanmadi.");
                }).ConfigureAwait(false);
            }
            ScanInProgress = false;
            await RunOnUiThreadAsync(() => IsBusy = false).ConfigureAwait(false);
        }
    }

    /// <summary>2026-10-06 (О-01): отсканирован штрихкод размера — вариант уже известен; окно добавления товара
    /// берёт его через <see cref="TakeScannedVariant"/> и не открывает выбор размера.</summary>
    /// <summary>2026-12-20 (фото с кассы клиента 1.18.12): этикетка весов со старым PLU, который теперь у другого товара. Кассир выбирает товар по названию:
    /// первая кнопка — прежний товар номера (весы со старым списком печатают именно его), вторая — нынешний, «Отмена» и Enter — ничего не добавлять.
    /// Прежнего товара в каталоге нет (архив, удалён) — остаётся одна кнопка с нынешним. null — ничего не добавлять.</summary>
    private async Task<CatalogProductTileVm?> ChooseStaleLabelProductAsync(ScalePluHistory.LabelProblem problem, CatalogProductTileVm? current)
    {
        var cancel = Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish");
        var previous = string.IsNullOrEmpty(problem.OldProductId)
            ? null
            : CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, problem.OldProductId, StringComparison.Ordinal));
        if (current is null)
            return previous;
        if (previous is null)
            return await _prompts.ConfirmAsync(problem.Message, ScalePluHistory.AddButtonText(current.Title), cancel).ConfigureAwait(true) ? current : null;
        var pick = await _prompts.ChooseAsync(problem.Message, ScalePluHistory.AddButtonText(previous.Title), ScalePluHistory.AddButtonText(current.Title), cancel).ConfigureAwait(true);
        return pick switch
        {
            0 => previous,
            1 => current,
            _ => null,
        };
    }

    private (string ProductId, ProductVariantDto Variant)? _scannedVariant;

    /// <summary>Вариант из скана штрихкода размера для этого товара (один раз); null — скана размера не было.</summary>
    public ProductVariantDto? TakeScannedVariant(string productId)
    {
        if (_scannedVariant is not { } scanned || !string.Equals(scanned.ProductId, productId, StringComparison.OrdinalIgnoreCase))
            return null;
        _scannedVariant = null;
        return scanned.Variant;
    }

    /// <summary>2026-10-06 (Р-08): в сфере «Одежда» весовой код — только с явно настроенным префиксом.</summary>
    private static bool WeightBarcodeAllowedHere(string barcode)
    {
        if (!MarketSpheres.IsClothing)
            return true;
        var code = barcode.Trim();
        if (code.Length < 2)
            return false;
        var prefix = code[..2];
        var allowed = WeightBarcodeParser.AmountPrefixes.Contains(prefix) || WeightBarcodeParser.WeightPrefixes.Contains(prefix);
        if (!allowed)
            PosLogger.Log($"[DEBUG] Clothing mode: prefix {prefix} is not set up as a scale label — not parsed as weight.", "CART");
        return allowed;
    }

    /// <summary>«Дополнительные штрихкоды» (2026-09-21): если отсканированный код — это доп.
    /// штрихкод варианта (не основной штрихкод товара) и у варианта задано название, строка
    /// чека получает комбинированное имя «Название товара + название варианта» (например,
    /// «Асу вода» + «Клубничный» → «Асу вода Клубничный»), как на сайте. Количество варианта
    /// ("Кол-во в упаковке") здесь намеренно не используется — это просто описательное поле
    /// сайта, а не множитель для количества строки чека.</summary>
    private static string? ResolveVariantLineName(CatalogProductTileVm product, string scannedBarcode)
    {
        var variant = product.AlternateBarcodeVariants?.FirstOrDefault(v =>
            string.Equals(v.Barcode?.Trim(), scannedBarcode, StringComparison.OrdinalIgnoreCase));
        if (variant is null || string.IsNullOrWhiteSpace(variant.Name))
            return null;

        return $"{product.Title} {variant.Name}".Trim();
    }

    /// <summary>2026-11-12 (ХМ3): добавить в чек N единиц по скану коробки. Количество кладётся в поле «Количество» на время добавления
    /// (так делают окна кассы: проверка остатка и ввод идут тем же путём) и возвращается обратно, даже если добавление отменили.
    /// Если кассир заранее набрал количество (2 коробки) — оно умножается на N.</summary>
    private async Task AddScannedPackAsync(CatalogProductTileVm product, AlternateBarcodeVariant variant, double packQuantity)
    {
        var previous = ManualQuantity;
        var typed = double.TryParse(previous?.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var t)
            && t >= 1d ? Math.Round(t) : 1d;
        var total = packQuantity * typed;
        var text = PackScanRules.QuantityText(total);
        await RunOnUiThreadAsync(() =>
        {
            ManualQuantity = text;
            CartMessage = PackScanRules.Label(variant, packQuantity) + " → +" + text + " " + (product.Unit ?? "");
        }).ConfigureAwait(true);
        try
        {
            await AddFoundCatalogProductAsync(product).ConfigureAwait(true);
        }
        finally
        {
            // Поле обычно сбрасывается само после добавления; если нет (настройка «не сбрасывать») или добавление отменено — вернуть прежнее.
            await RunOnUiThreadAsync(() =>
            {
                if (ManualQuantity == text)
                    ManualQuantity = previous ?? "1";
            }).ConfigureAwait(true);
        }
    }

    private async Task AddFoundCatalogProductAsync(CatalogProductTileVm product, string? lineNameOverride = null)
    {
        if (_addProductFromCatalog != null)
            await _addProductFromCatalog(product, lineNameOverride).ConfigureAwait(true);
        else
            await RunOnUiThreadAsync(() => AddProductFromCatalog(product, lineNameOverride)).ConfigureAwait(false);
    }

    /// <summary>2026-09-17: скан не нашёл товар в локальном кэше — прежде чем показать кассиру
    /// "не найдено", быстро спрашиваем сервер напрямую (поиск по штрих-коду). Локальный кэш
    /// синхронизируется периодически и может на минуту-другую отставать от сайта: товар уже
    /// добавлен/изменён в NurCRM, а кассир ещё не видит его при сканировании. Короткий таймаут
    /// и антидребезг промахов — чтобы повторные сканы несуществующего кода не долбили сервер и
    /// не подвешивали интерфейс, если сети нет вовсе.</summary>
    private sealed record BarcodeServerLookup(CatalogProductTileVm? Product, bool Unavailable);

    private async Task<BarcodeServerLookup> TryFindProductOnServerAsync(string barcode)
    {
        // 2026-10-15: намеренный автономный режим (UseLocalOperations) — товары и так создаются
        // локально (ProductEditDialog), сервер не спрашиваем: сразу «не найдено» → предложение
        // добавить товар, как было до 1.17.58. Проверяем раньше CatalogApi: в автономном
        // запуске API может быть не создан, и это не повод блокировать добавление товара.
        // 2026-10-16: и раньше IsServerOutage — при автономном входе без интернета монитор аварии
        // тоже уходит в Outage, и скан незнакомого кода говорил «сервер недоступен» вместо
        // предложения добавить товар локально.
        if (OfflineModeHelper.UseLocalOperations)
            return new(null, false);

        // 2026-10-15: авария сервера (временная) — «сервер недоступен», новый товар не создаём:
        // иначе после восстановления связи появится дубль товара, который уже есть на сайте.
        if (OfflineModeHelper.IsServerOutage)
            return new(null, true);

        if (string.IsNullOrWhiteSpace(barcode) || PosApp.CatalogApi is null)
            return new(null, true);

        if (_serverBarcodeMissCache.TryGetValue(barcode, out var missedAt) &&
            DateTime.UtcNow - missedAt < ServerBarcodeMissTtl)
            return new(null, false);

        try
        {
            using var cts = new CancellationTokenSource(ServerBarcodeLookupTimeout);
            var results = await PosApp.CatalogApi.ProductsSearchAsync(barcode, limit: 5, cts.Token).ConfigureAwait(true);
            // 2026-11-06 (класс Б, Б-2): запись найденного на сервере товара — общая с ProductCodeLookup (полная карточка, слияние «только пустые поля»,
            // поиск среди доп. штрихкодов); раньше плитка из ответа поиска перезаписывала полную запись пустыми PLU, артикулом, фасовкой и закупкой.
            // 2026-11-28 (аудит штрихкодов): сверка ответа — по всем записям кода (12 ↔ 13 цифр, GTIN-14 ↔ EAN-13), как на складе (ProductCodeLookup.FindOnServerAsync). Раньше только
            // «как пришёл»: сканер дал UPC-A «762497741537», на сервере товар с «0762497741537» — касса считала товар новым и предлагала завести дубль.
            var resolved = await ProductCodeLookup.ResolveServerResultsAsync(PosApp.CatalogApi, results, ProductCodeLookup.Candidates(barcode), PosApp.Settings?.ApiBaseUrl ?? "").ConfigureAwait(true);
            if (resolved.Tile == null)
            {
                if (resolved.Unavailable)
                    return new(null, true);
                _serverBarcodeMissCache[barcode] = DateTime.UtcNow;
                return new(null, false);
            }

            var tile = resolved.Tile;

            PosLogger.Log($"[DEBUG] Barcode '{barcode}' missing from local cache but found on server: productId={tile.Id}.", "CART");
            return new(tile, false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Server barcode fallback lookup failed for '{barcode}': {ex.GetType().Name}: {ex.Message}", "CART");
            return new(null, true);
        }
    }
}
