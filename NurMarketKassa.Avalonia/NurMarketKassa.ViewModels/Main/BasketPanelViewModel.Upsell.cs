// 2026-12-18 (волна 2 аудита): вынесено из BasketPanelViewModel.cs без изменений — умная допродажа и аренда из чека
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
    // ── Умная допродажа (2026-10-01) ─────────────────────────────────────────────────────────
    // Одна подсказка над итогом чека: товар, который часто покупают вместе с товарами чека
    // (UpsellService, считает по истории чеков на этой кассе). «Добавить» идёт тем же путём, что
    // нажатие на товар в каталоге (размер/цвет, пачка/штука, весы, остаток). «Пропустить» — этот
    // товар в этом чеке больше не предлагается. Показы и ответы пишутся в UpsellEvents.

    private UpsellSuggestion? _upsell;
    private int _upsellVersion;

    public bool HasUpsell => _upsell != null;

    /// <summary>2026-10-02, владелец: «прокат — в кассе тоже внутри добавь». Кнопка «Прокат» в меню
    /// «Ещё» у чека — в сферах «Одежда» и «Услуги».</summary>
    // 2026-10-20: прокат во всех сферах (было «Одежда»/«Услуги»); скрыт в «Показывать разделы» — пункта нет.
    public bool ShowRental => MarketSpheres.HasRentals && !SectionVisibility.IsHidden("kassa.rental");

    /// <summary>2026-10-02: «Оформить как прокат» из окна оплаты — главное окно открывает «Новый прокат» с
    /// вещами чека и клиентом; возвращает созданный прокат и стоимость проката (null — отменили).</summary>
    public Func<IReadOnlyList<RentalItem>, string?, string?, Task<(RentalDto Rental, double Total)?>>? RentalFromCart { get; set; }

    /// <summary>Вещи чека → «Новый прокат»; после оформления товары заменяются строкой
    /// «Прокат №N: вещи, до ДД.ММ, залог …» на стоимость проката и снова открывается оплата. На бумажном
    /// чеке — номер проката и сумма; по этому номеру прокат закрывают при возврате.</summary>
    private async Task ConvertCartToRentalAsync(string? clientId, string? clientName)
    {
        if (RentalFromCart is null)
            return;
        var items = new List<RentalItem>();
        var customs = new List<(string Name, double Price, double Qty)>();
        foreach (var it in CartDisplayHelper.EnumerateItems(_cart.Root))
        {
            var qty = CartDisplayHelper.LineQuantity(it);
            if (CartDisplayHelper.IsCustomLine(it))
            {
                customs.Add((CartDisplayHelper.ItemName(it), CartDisplayHelper.UnitPrice(it), qty));
                continue;
            }
            var productId = CartDisplayHelper.TryProductId(it);
            if (string.IsNullOrWhiteSpace(productId))
                continue;
            string? Field(string name) => it.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var title = CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, productId, StringComparison.OrdinalIgnoreCase))?.Title
                        ?? CartDisplayHelper.ItemName(it);
            items.Add(new RentalItem(productId, CartDisplayHelper.ServerVariantId(it), title, Field("variant_size") ?? "", Field("variant_color") ?? "", qty));
        }
        if (items.Count == 0)
        {
            CartMessage = Tr.T("В чеке нет товаров для проката.", "Чекте прокат үчүн товар жок.", "No products in the receipt to rent.", "Fişte kiralanacak ürün yok.", "Chekda prokat uchun mahsulot yo'q.");
            return;
        }

        (RentalDto Rental, double Total)? result;
        try
        {
            result = await RentalFromCart(items, clientId, clientName).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Прокат из чека: окно не открылось ({ex.Message}).", "WARNING");
            return;
        }
        if (result is not { } done)
            return;

        var r = done.Rental;
        var deposit = r.IsDocumentDeposit
            ? Tr.T("залог: документ", "күрөө: документ", "deposit: document", "depozito: belge", "garov: hujjat")
            : r.DepositAmount > 0
                ? Tr.T($"залог {r.DepositAmount:0.##} сом", $"күрөө {r.DepositAmount:0.##} сом", $"deposit {r.DepositAmount:0.##} som", $"depozito {r.DepositAmount:0.##} som", $"garov {r.DepositAmount:0.##} so'm")
                : "";
        // 2026-12-20: НЕ переводить на 5 языков. Это не надпись, а имя строки чека: оно уходит на сервер и на бумажный чек, по префиксу «Прокат №N:»
        // строку ищут StartsWith (ниже, RemoveRentalLine, тесты) и разбирает RentalReceiptInfoStore (Regex «Прокат №\s*(\d+)»); переведённая строка не нашлась бы.
        var line = $"Прокат №{r.Number}:{string.Join(", ", r.Items.Select(i => i.Label))}, до {r.DateTo:dd.MM}" + (deposit.Length > 0 ? ", " + deposit : "");

        // Товары уходят в прокат (склад списывает документ проката), а в чеке остаётся только стоимость проката.
        _cart.Clear();
        foreach (var c in customs)
            AddCustomItem(c.Name, Math.Abs(c.Price), c.Qty, c.Price < 0);
        if (done.Total > 0)
            AddCustomItem(line, done.Total, 1, false);
        SyncLinesAndTotals();
        PosLogger.Log($"Прокат №{r.Number} из чека: {items.Count} вещ., стоимость {done.Total:0.00}.", "RENTAL");
        CartMessage = Tr.T($"Прокат №{r.Number} оформлен. Номер — на чеке, по нему закроете прокат при возврате.",
            $"Прокат №{r.Number} түзүлдү. Номери — чекте, кайтарганда ушул номер боюнча жабасыз.",
            $"Rental #{r.Number} created. The number is on the receipt — use it to close the rental on return.",
            $"Kiralama №{r.Number} oluşturuldu. Numara fişte — iadede bununla kapatın.",
            $"Prokat №{r.Number} rasmiylashtirildi. Raqami chekda — qaytarishda shu raqam bilan yopasiz.");
        // 2026-11-06 (Л4-09): для «Отменить прокат», если оплату отменят. Аудит Этапа 2, С-2: привязка к ЧЕКУ (вкладке), а не ко всей кассе.
        if (!string.IsNullOrEmpty(_activeSessionId))
            _rentalsAwaitingPayment[_activeSessionId] = r;
        if (Lines.Count > 0 && PayCommand.CanExecute(null))
            PayCommand.Execute(null);
    }

    /// <summary>Забыть привязки проката к чекам, которых больше нет (закрыли вкладку, оплатили и т. п.).</summary>
    private void PruneRentalBindings()
    {
        foreach (var id in _rentalsAwaitingPayment.Keys.Where(id => _sessions.All(s => s.Id != id)).ToList())
            _rentalsAwaitingPayment.Remove(id);
        foreach (var id in _cancelledRentalLines.Keys.Where(id => _sessions.All(s => s.Id != id)).ToList())
            _cancelledRentalLines.Remove(id);
    }

    private void RemoveRentalLine(string prefix)
    {
        foreach (var item in _cart.Items.Where(i => i.Name.StartsWith(prefix, StringComparison.Ordinal) && !string.IsNullOrEmpty(i.Id)).ToList())
            _cart.RemoveItem(item.Id!);
    }

    /// <summary>2026-11-06 (аудит №5, Л4-09): закрывает на сервере прокат (по id), оформленный из чека, но не оплаченный: вещи возвращаются на склад, залог возвращается
    /// (то же, что «Принять возврат» без штрафа). true — прокат закрыт. Задаёт главное окно; пусто — вопрос об отмене проката не задаётся.</summary>
    public Func<string, Task<bool>>? CancelUnpaidRental { get; set; }

    /// <summary>2026-11-06 (Л4-09): оплату чека с прокатом отменили. Спрашиваем: «Отменить прокат №N» (вещи вернутся, залог вернётся) или «Оставить» (чек с прокатом ждёт оплаты).
    /// Прокат не отменяется сам: решает кассир. Отменили — строка «Прокат №N…» убирается из чека.</summary>
    internal async Task OfferCancelUnpaidRentalAsync(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || CancelUnpaidRental is not { } cancelRental)
            return;
        // Всё про чеки и корзину читаем в потоке интерфейса. Спрашиваем только в чеке, где прокат оформлен и его строка ещё стоит; иначе (чек очистили, строку убрали) привязка просто забывается.
        RentalDto? found = null;
        await _dispatcher.InvokeAsync(() =>
        {
            PruneRentalBindings();
            if (!_rentalsAwaitingPayment.TryGetValue(sessionId, out var r) || !string.Equals(sessionId, _activeSessionId, StringComparison.Ordinal))
                return;
            var prefix = $"Прокат №{r.Number}:";
            if (_cart.Items.Any(i => i.Name.StartsWith(prefix, StringComparison.Ordinal)))
                found = r;
            else
                _rentalsAwaitingPayment.Remove(sessionId);
        }).ConfigureAwait(false);
        if (found is not { } rental)
            return;
        var number = rental.Number;
        var rentalId = rental.Id;
        var linePrefix = $"Прокат №{number}:";
        // 2026-11-06 (Б2-Л, живой тест Этапа 2): при залоге 0 и без документа в вопросе не пишем «залог принят» и «залог вернёте сами».
        var hasDeposit = rental.IsDocumentDeposit || rental.DepositAmount > 0;
        var cancel = await _prompts.ConfirmAsync(
            !hasDeposit
                ? Tr.T($"Прокат №{number} оформлен, но не оплачен: вещи списаны со склада. Отменить прокат? Вещи вернутся на склад.",
                    $"Прокат №{number} түзүлдү, бирок төлөнгөн жок: буюмдар складдан чыгарылды. Прокат жокко чыгарылсынбы? Буюмдар складга кайтат.",
                    $"Rental #{number} was created but not paid: the items are written off the stock. Cancel the rental? The items return to stock.",
                    $"Kiralama №{number} oluşturuldu ama ödenmedi: ürünler stoktan düşüldü. Kiralama iptal edilsin mi? Ürünler stoğa döner.",
                    $"Prokat №{number} rasmiylashtirildi, lekin to'lanmadi: buyumlar ombordan chiqarildi. Prokat bekor qilinsinmi? Buyumlar omborga qaytadi.")
                : Tr.T($"Прокат №{number} оформлен, но не оплачен: вещи списаны со склада, залог принят. Отменить прокат? Вещи вернутся на склад, а залог вы вернёте клиенту сами.",
                $"Прокат №{number} түзүлдү, бирок төлөнгөн жок: буюмдар складдан чыгарылды, күрөө алынды. Прокат жокко чыгарылсынбы? Буюмдар складга кайтат, күрөөнү кардарга өзүңүз кайтарасыз.",
                $"Rental #{number} was created but not paid: the items are written off the stock and the deposit is taken. Cancel the rental? The items return to stock and you give the deposit back to the client yourself.",
                $"Kiralama №{number} oluşturuldu ama ödenmedi: ürünler stoktan düşüldü, depozito alındı. Kiralama iptal edilsin mi? Ürünler stoğa döner, depozitoyu müşteriye siz iade edersiniz.",
                $"Prokat №{number} rasmiylashtirildi, lekin to'lanmadi: buyumlar ombordan chiqarildi, garov olindi. Prokat bekor qilinsinmi? Buyumlar omborga qaytadi, garovni mijozga o'zingiz qaytarasiz."),
            Tr.T("Отменить прокат", "Прокатты жокко чыгаруу", "Cancel rental", "Kiralamayı iptal et", "Prokatni bekor qilish"),
            Tr.T("Оставить", "Калтыруу", "Keep", "Bırak", "Qoldirish"),
            danger: true).ConfigureAwait(false);
        if (!cancel)
        {
            CartMessage = Tr.T($"Прокат №{number} ждёт оплаты — нажмите «Оплатить».", $"Прокат №{number} төлөмдү күтүп турат — «Төлөө» баскычын басыңыз.",
                $"Rental #{number} is waiting for payment — press “Pay”.", $"Kiralama №{number} ödeme bekliyor — «Öde»ye basın.", $"Prokat №{number} to'lovni kutmoqda — «To'lash»ni bosing.");
            return;
        }

        var closed = false;
        try
        {
            closed = await cancelRental(rentalId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Прокат №{number}: отмена не вышла ({ex.GetType().Name}: {ex.Message}).", "RENTAL");
        }

        if (!closed)
        {
            _prompts.ShowError(Tr.T($"Не удалось отменить прокат №{number}. Он остаётся в программе: закройте его вручную — «Прокат» → номер → «Принять возврат».",
                $"Прокат №{number} жокко чыгарылган жок. Ал программада калды: кол менен жабыңыз — «Прокат» → номер → «Кайтарууну кабыл алуу».",
                $"Could not cancel rental #{number}. It is still open: close it by hand — “Rentals” → number → “Take back”.",
                $"Kiralama №{number} iptal edilemedi. Açık kaldı: elle kapatın — «Kiralama» → numara → «İadeyi al».",
                $"Prokat №{number} bekor qilinmadi. U ochiq qoldi: qo'lda yoping — «Prokat» → raqam → «Qaytarishni qabul qilish»."));
            return;
        }

        // 2026-11-06 (С-2): остаток размеров в кеше растёт сразу (вещи вернулись на склад) — как при «Принять возврат» в окне проката.
        foreach (var item in rental.Items)
        {
            if (item.ProductId is not { Length: > 0 } pid)
                continue;
            if (item.VariantId is { Length: > 0 } vid)
                ProductVariantCache.Adjust(pid, vid, item.Qty);
            ProductVariantCache.MarkStale(pid);
        }
        // 2026-11-06 (С-2): залог кассир отдаёт сам — называем, что именно (деньги или документ), как в окне «Прокат».
        var depositText = rental.IsDocumentDeposit
            ? Tr.T("документ" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"),
                "документ" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"),
                "document" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"),
                "belge" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"),
                "hujjat" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"))
            : rental.DepositAmount > 0
                ? Tr.T($"{rental.DepositAmount:0.##} сом", $"{rental.DepositAmount:0.##} сом", $"{rental.DepositAmount:0.##} som", $"{rental.DepositAmount:0.##} som", $"{rental.DepositAmount:0.##} so'm")
                : Tr.T("деньги/документ", "акча/документ", "money/document", "para/belge", "pul/hujjat");
        var doneText = !hasDeposit
            ? Tr.T($"Прокат №{number} отменён. Примите вещи.", $"Прокат №{number} жокко чыгарылды. Буюмдарды кабыл алыңыз.",
                $"Rental #{number} cancelled. Take the items back.", $"Kiralama №{number} iptal edildi. Ürünleri teslim alın.", $"Prokat №{number} bekor qilindi. Buyumlarni qabul qiling.")
            : Tr.T($"Прокат №{number} отменён. Верните клиенту залог ({depositText}) и примите вещи.",
            $"Прокат №{number} жокко чыгарылды. Кардарга күрөөнү ({depositText}) кайтарыңыз жана буюмдарды кабыл алыңыз.",
            $"Rental #{number} cancelled. Give the client the deposit back ({depositText}) and take the items back.",
            $"Kiralama №{number} iptal edildi. Müşteriye depozitoyu ({depositText}) iade edin ve ürünleri teslim alın.",
            $"Prokat №{number} bekor qilindi. Mijozga garovni ({depositText}) qaytaring va buyumlarni qabul qiling.");
        PosLogger.Log($"Прокат №{number}: оплату отменили — прокат закрыт кассиром без штрафа (вещи на склад, залог клиенту).", "RENTAL");
        await _dispatcher.InvokeAsync(() =>
        {
            // Строка «Прокат №N: …» (стоимость проката) больше не нужна; остальные строки чека остаются как были.
            // 2026-11-06 (С-2): убираем её из ТОГО чека, где прокат оформлен; если кассир успел уйти на другую вкладку — строка уйдёт при возврате на ту вкладку.
            _rentalsAwaitingPayment.Remove(sessionId);
            if (string.Equals(sessionId, _activeSessionId, StringComparison.Ordinal))
            {
                RemoveRentalLine(linePrefix);
                SyncLinesAndTotals();
            }
            else
                _cancelledRentalLines[sessionId] = linePrefix;
            CartMessage = doneText;
            _prompts.ShowWarning(doneText); // деньги/документ клиенту — не терять за исчезающей строкой состояния
        }).ConfigureAwait(false);
    }

    public string UpsellProductText => _upsell is null
        ? ""
        : $"{_upsell.Product.Title} — {_upsell.Price.ToString("0.##", CultureInfo.InvariantCulture)} {Tr.T("сом", "сом", "som", "som", "so'm")}";

    public string UpsellReasonText => _upsell is null
        ? ""
        : Tr.T($"Берут вместе с «{_upsell.TriggerTitle}» ({_upsell.Together} чек.)",
            $"«{_upsell.TriggerTitle}» менен бирге алышат ({_upsell.Together} чек)",
            $"Bought together with “{_upsell.TriggerTitle}” ({_upsell.Together} receipts)",
            $"«{_upsell.TriggerTitle}» ile birlikte alınıyor ({_upsell.Together} fiş)",
            $"«{_upsell.TriggerTitle}» bilan birga olinadi ({_upsell.Together} chek)");

    private void SetUpsell(UpsellSuggestion? suggestion)
    {
        if (suggestion != null && _upsellShown.Add(suggestion.Product.Id))
        {
            var key = _upsellCartKey;
            _ = Task.Run(() => UpsellService.Record("shown", suggestion, key));
        }

        _upsell = suggestion;
        OnPropertyChanged(nameof(HasUpsell));
        OnPropertyChanged(nameof(UpsellProductText));
        OnPropertyChanged(nameof(UpsellReasonText));
        (AcceptUpsellCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (SkipUpsellCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private async void ScheduleUpsell()
    {
        var version = Interlocked.Increment(ref _upsellVersion);
        try
        {
            // Строки чека перестраиваются пачкой событий (очистка + добавление заново), и на миг
            // чек выглядит пустым. Решаем только после паузы, иначе подсказка «начинала новый чек»
            // посреди текущего и снова предлагала пропущенный товар (найдено проверкой 01.10).
            await Task.Delay(300).ConfigureAwait(false);
            if (version != Volatile.Read(ref _upsellVersion))
                return;

            List<(string ProductId, string Title)>? cart = null;
            HashSet<string>? skipped = null;
            await _dispatcher.InvokeAsync(() =>
            {
                if (version != Volatile.Read(ref _upsellVersion))
                    return;
                if (Lines.Count == 0)
                {
                    // Чек оплачен или очищен — следующий чек начинается с чистого листа.
                    _upsellCartKey = Guid.NewGuid().ToString("N");
                    _upsellSkipped.Clear();
                    _upsellShown.Clear();
                    SetUpsell(null);
                    return;
                }

                if (!UpsellService.Enabled)
                {
                    SetUpsell(null);
                    return;
                }

                cart = Lines.Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
                    .Select(l => (l.ProductId, l.Title)).ToList();
                skipped = new HashSet<string>(_upsellSkipped, StringComparer.OrdinalIgnoreCase);
            }).ConfigureAwait(false);
            if (cart is null || skipped is null)
                return;

            var suggestion = await Task.Run(() => UpsellService.Suggest(cart, skipped)).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                if (version == Volatile.Read(ref _upsellVersion))
                    SetUpsell(suggestion);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Допродажа: подсказка не подобрана ({ex.Message}).", "WARNING");
        }
    }

    private async Task AcceptUpsellAsync()
    {
        var suggestion = _upsell;
        if (suggestion is null)
            return;
        var key = _upsellCartKey;
        _ = Task.Run(() => UpsellService.Record("accepted", suggestion, key));
        _upsellSkipped.Add(suggestion.Product.Id);   // удалят из чека — снова не предлагать
        SetUpsell(null);
        ManualQuantity = "1";
        await AddFoundCatalogProductAsync(suggestion.Product).ConfigureAwait(true);
    }

    private void SkipUpsell()
    {
        var suggestion = _upsell;
        if (suggestion is null)
            return;
        var key = _upsellCartKey;
        _ = Task.Run(() => UpsellService.Record("skipped", suggestion, key));
        _upsellSkipped.Add(suggestion.Product.Id);
        // Следующую подсказку покажем, когда кассир добавит ещё товар, — не навязываемся.
        SetUpsell(null);
    }

    private void NotifyLineState()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasLines));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
