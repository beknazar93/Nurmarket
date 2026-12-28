using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>
/// «Некорректные чеки» (этап 2 бэклога «Доработки и добавление функционала») — объединяет
/// постоянный журнал <see cref="IrregularReceiptsStore"/> (продажи при нулевом остатке) с
/// живыми записями офлайн-очереди <see cref="OfflinePendingSalesStore"/>, которые ещё не
/// синхронизированы (в процессе / ошибка) — вторые не дублируются в отдельное хранилище,
/// так как OfflineSales уже сама по себе постоянная таблица для незавершённых записей
/// (удаляется только при успешной синхронизации).
/// </summary>
public partial class IrregularReceiptsWindow : Window
{
    public IrregularReceiptsWindow()
    {
        InitializeComponent();
        // Esc: сначала всплывающий чек, потом само окно.
        EscapeKey.Attach(this, () =>
        {
            if (!ReceiptDetailsPopup.IsOpen)
                return false;
            ReceiptDetailsPopup.IsOpen = false;
            return true;
        });
    }

    // 2026-11-27 (живой проход, G): первое открытие ~7 с — чтение базы (журнал и очередь, SQLite под общим замком LanJournal) шло в потоке окна.
    // Теперь первое чтение — фоном, окно рисуется сразу («Загружаю…» — пустая таблица без надписи «пусто»), результат тот же.
    private async void Window_Loaded(object? sender, RoutedEventArgs e)
    {
        var version = ++_loadVersion;
        EmptyText.IsVisible = false;
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (irregular, queue) = await System.Threading.Tasks.Task.Run(() => (IrregularReceiptsStore.LoadAll(), OfflinePendingSalesStore.LoadAllUnsynced())).ConfigureAwait(true);
            if (version != _loadVersion)
                return; // пока читали, список уже перечитали кнопкой
            BuildRows(irregular, queue);
            if (watch.ElapsedMilliseconds > 1000)
                PosLogger.Log($"«Некорректные чеки»: чтение базы {watch.ElapsedMilliseconds} мс (журнал {irregular.Count}, очередь {queue.Count}).", "PERF");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"«Некорректные чеки» не загрузились: {ex.Message}", "WARNING");
            LoadRows();
        }
    }

    private int _loadVersion;

    private void Refresh_Click(object? sender, RoutedEventArgs e) => LoadRows();

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Возвращает отклонённые сервером чеки в очередь на выгрузку.
    ///
    /// До 2026-09-23 отсюда не было вообще никакого выхода: чек, который сервер отверг один раз
    /// (например, товар успели удалить на сайте), навсегда оставался в статусе failed — деньги
    /// в кассе, продажи в NurCRM нет. Повтор сделан кнопкой, а не автоматикой: сервер уже сказал
    /// «нет», и молча повторять это в цикле — прямой путь к дублям.</summary>
    private async void Retry_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            // 2026-10-30: кнопка активна только когда есть отклонённые чеки; на случай гонки — спокойное пояснение, а не красная ошибка.
            if (_failedCount == 0)
            {
                LoadRows();
                return;
            }
            // 2026-10-20 (живой аудит кассы, К11): было одно нажатие без вопроса — а в списке висел чек на 387 378,89,
            // который сервер уже отклонил. Теперь — какие чеки уйдут, на какую сумму и почему сервер отказал в прошлый раз.
            var failed = OfflinePendingSalesStore.LoadAll()
                .Where(s => string.Equals(s.Status, OfflineSaleEntry.Failed, System.StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.CreatedAt)
                .ToList();
            if (failed.Count > 0)
            {
                var list = string.Join("\n", failed.Take(6).Select(s =>
                {
                    var (reason, _) = ReceiptHistoryService.DescribeUploadError(s.LastError);
                    reason ??= s.LastError;
                    if (reason is { Length: > 140 })
                        reason = reason[..140] + "…";
                    return $"• {s.CreatedAt.LocalDateTime:dd.MM HH:mm} — {TryComputeTotalText(s.CartJson)}"
                           + (string.IsNullOrWhiteSpace(reason) ? "" : "\n   " + Tr.T("Сервер ответил: ", "Сервер жооп берди: ", "Server said: ", "Sunucu yanıtı: ", "Server javobi: ") + reason);
                }));
                if (failed.Count > 6)
                    list += "\n…";
                if (await PosMessageBox.ShowModalAsync(this,
                        Tr.T($"Отправить на сервер повторно чеков: {failed.Count}?\n\n{list}\n\nСервер уже отказал им один раз. Отправляйте, только если сумма верная и причина отказа устранена.",
                            $"Серверге кайра жөнөтүлө турган чектер: {failed.Count}?\n\n{list}\n\nСервер аларды бир жолу четке каккан. Сумма туура болсо жана себеби жоюлса гана жөнөтүңүз.",
                            $"Resend {failed.Count} receipt(s) to the server?\n\n{list}\n\nThe server has already rejected them once. Send only if the amount is right and the reason is fixed.",
                            $"{failed.Count} fiş sunucuya yeniden gönderilsin mi?\n\n{list}\n\nSunucu bunları bir kez reddetti. Yalnızca tutar doğruysa ve neden giderildiyse gönderin.",
                            $"{failed.Count} ta chek serverga qayta yuborilsinmi?\n\n{list}\n\nServer ularni bir marta rad etgan. Faqat summa to'g'ri va sabab bartaraf etilgan bo'lsa yuboring."),
                        Tr.T("Отправить повторно", "Кайра жөнөтүү", "Resend", "Yeniden gönder", "Qayta yuborish"),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning,
                        // 2026-10-22 (модалки, пакет 4): глагол «Отправить» вместо «Продолжить».
                        confirmText: Tr.T("Отправить", "Жөнөтүү", "Send", "Gönder", "Yuborish"),
                        cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true) != MessageBoxResult.Yes)
                    return;
            }

            var count = OfflinePendingSalesStore.RequeueFailed();
            ShowMessage(count > 0
                ? Tr.T($"Возвращено в очередь: {count}. Касса отправит их при ближайшей синхронизации.",
                    $"Кезекке кайтарылды: {count}. Касса аларды жакынкы синхрондоштурууда жөнөтөт.",
                    $"Returned to the queue: {count}. The till will send them at the next sync.",
                    $"Kuyruğa geri alındı: {count}. Kasa bunları bir sonraki senkronizasyonda gönderecek.",
                    $"Navbatga qaytarildi: {count}. Kassa ularni keyingi sinxronlashda yuboradi.")
                : Tr.T("Эти чеки отклонены сервером по существу — исправьте причину или закройте их без отправки.",
                    "Бул чектерди сервер маңызы боюнча четке какты — себебин оңдоңуз же жөнөтпөй жабыңыз.",
                    "The server rejected these receipts on the merits — fix the reason or close them without sending.",
                    "Sunucu bu fişleri esastan reddetti — nedeni düzeltin veya göndermeden kapatın.",
                    "Server bu cheklarni mohiyati bo'yicha rad etdi — sababini tuzating yoki yubormasdan yoping."));
            LoadRows();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Повторная отправка чеков не удалась: {ex}", "WARNING");
            ShowMessage(Tr.T("Не удалось вернуть чеки в очередь: ", "Чектерди кезекке кайтаруу мүмкүн болгон жок: ", "Could not return the receipts to the queue: ", "Fişler kuyruğa geri alınamadı: ", "Cheklarni navbatga qaytarib bo'lmadi: ") + ServerOutageMonitor.UserText(ex));
        }
    }

    private void ShowMessage(string text)
    {
        ErrorText.Text = text;
        ErrorText.IsVisible = true;
    }

    // 2026-10-30 («Некорректные чеки»: 8 возвратов + 1 продажа висели без действий, «Отправить повторно» была бесполезна): строки сгруппированы
    // по причине (фильтры сверху), у каждой — свои кнопки: «Показать», «Отправить» (только отклонённые сервером чеки очереди) и «Закрыть».
    private enum Kind { Failed, Overpaid, Stock, Pending, ShiftNote, Bonus, BelowCost }

    private List<RowVm> _rows = new();
    private Kind? _filter;
    private bool _showClosed;
    private int _failedCount;
    private int _closedCount;

    private static string KindTitle(Kind kind) => kind switch
    {
        Kind.Failed => Tr.T("Ошибка отправки на сервер", "Серверге жиберүү катасы", "Error sending to the server", "Sunucuya gönderme hatası", "Serverga yuborishda xato"),
        Kind.Overpaid => Tr.T("Возврат больше положенного", "Кайтаруу тийиштүүдөн көп", "Return above the due amount", "İade gerekenden fazla", "Qaytarish keragidan ko'p"),
        // 2026-11-01: смена закрыта «с пометкой» — внесения/изъятия не успели уйти на сервер.
        Kind.ShiftNote => Tr.T("Смена закрыта с пометкой", "Смена белги менен жабылды", "Shift closed with a note", "Vardiya notla kapatıldı", "Smena izoh bilan yopildi"),
        // 2026-11-02 (аудит №2, К3-10): сервер не принял начисление/списание баллов — скидка бонусами выдана, баллы не списаны.
        Kind.Bonus => Tr.T("Баллы не приняты сервером", "Баллдарды сервер кабыл алган жок", "Points not accepted by the server", "Puanlar sunucu tarafından kabul edilmedi", "Ballarni server qabul qilmadi"),
        // 2026-11-05 (сервер ceba67c): чек из очереди проведён с предупреждением «ниже закупки».
        Kind.BelowCost => Tr.T("Проведён ниже закупки", "Сатып алуудан төмөн өткөрүлдү", "Posted below cost", "Alış fiyatının altında işlendi", "Xariddan past o'tkazildi"),
        Kind.Stock => Tr.T("Не хватило остатка", "Калдык жетпей калды", "Not enough stock", "Stok yetersiz", "Qoldiq yetarli emas"),
        _ => Tr.T("В процессе (ожидает выгрузку)", "Жүрүп жатат (жүктөлүүнү күтүүдө)", "In progress (awaiting upload)", "İşlemde (gönderilmeyi bekliyor)", "Jarayonda (yuklashni kutmoqda)"),
    };

    private void LoadRows()
    {
        _loadVersion++;
        // 2026-11-27 (G): из очереди — только невыгруженные (выгруженные строки ниже всё равно пропускались, а их JSON разбирался зря).
        BuildRows(IrregularReceiptsStore.LoadAll(), OfflinePendingSalesStore.LoadAllUnsynced());
    }

    private void BuildRows(List<IrregularReceiptEntry> irregular, List<OfflineSaleEntry> queue)
    {
        var rows = new List<RowVm>();
        _closedCount = 0;

        foreach (var entry in irregular)
        {
            if (entry.ClosedAt is not null)
            {
                _closedCount++;
                if (!_showClosed)
                    continue;
            }
            // 2026-10-20 (живой аудит кассы, К1): сервер записал возврат больше положенного — своя строка состояния.
            var overpaid = entry.Tag == IrregularReceiptEntry.ReturnOverpaid;
            var shiftNote = entry.Tag == IrregularReceiptEntry.ShiftClosedUnsentCash;
            var bonusRejected = entry.Tag == IrregularReceiptEntry.BonusRejected;
            var belowCost = entry.Tag == IrregularReceiptEntry.SoldBelowCost;
            var kind = belowCost ? Kind.BelowCost : bonusRejected ? Kind.Bonus : shiftNote ? Kind.ShiftNote : overpaid ? Kind.Overpaid : Kind.Stock;
            var hasCart = !string.IsNullOrEmpty(entry.CartJson) && entry.CartJson != "{}";
            rows.Add(new RowVm
            {
                CreatedAt = entry.CreatedAt,
                Kind = kind,
                IsInsufficientStock = !overpaid && !shiftNote && !bonusRejected && !belowCost,
                IsError = overpaid || shiftNote || bonusRejected || belowCost,
                StatusText = KindTitle(kind),
                Note = (entry.Note ?? "") + (entry.ClosedAt is null ? "" : "  [" + Tr.T("Закрыто: ", "Жабылды: ", "Closed: ", "Kapatıldı: ", "Yopildi: ") + entry.ClosedReason + "]"),
                RawNote = entry.Note ?? "",
                TotalText = FormatMoney(entry.Total),
                EntryId = entry.Id,
                Tag = entry.Tag, // 2026-12-25 (аудит кассы №17, п. 2)
                CartJson = hasCart ? entry.CartJson : null,
                IsClosed = entry.ClosedAt is not null,
                Cashier = entry.CashierName,
            });
        }

        _failedCount = 0;
        foreach (var sale in queue)
        {
            if (string.Equals(sale.Status, OfflineSaleEntry.Synced, System.StringComparison.OrdinalIgnoreCase))
                continue;

            var isFailed = string.Equals(sale.Status, OfflineSaleEntry.Failed, System.StringComparison.OrdinalIgnoreCase);
            // 2026-11-01 (чеки старше 7 суток по PIN владельца): такой чек сервер сам не примет — «Отправить» ему не нужна, есть «Провести по PIN владельца».
            var lateState = SyncService.GetLateAcceptState(sale);
            var late = lateState != LateAcceptState.NotApplicable;
            if (isFailed && !sale.CheckoutCompleted && !late)
                _failedCount++;
            // 2026-10-30 (приёмка): отказ «не хватило остатка» — в группу «Не хватило остатка» (оприходовать и отправить / закрыть).
            // 2026-12-23 (аудит №6, Н-2): сначала коды отказа (LastErrorCodes), текст — только для старых записей без кодов.
            var stockFail = isFailed && !late && (sale.LastErrorCodes is { Count: > 0 } codes ? ServerErrorCodes.HasStockCode(codes) : LooksLikeStockError(sale.LastError));
            var kind = stockFail ? Kind.Stock : isFailed ? Kind.Failed : Kind.Pending;
            // 2026-12-07 (ревью денег): «исход неизвестен» и отклонённые со следами отправки — продажа на сервере могла быть: есть «Проведён на сервере» (не «Закрыть без отправки», та снимает баллы)
            var maybePosted = isFailed && !sale.CheckoutCompleted && !sale.IsAutonomous && !late && !stockFail
                && (OfflinePendingSalesStore.IsOutcomeUnknown(sale) || OfflinePendingSalesStore.HasSendMark(sale));
            var unknown = isFailed && OfflinePendingSalesStore.IsOutcomeUnknown(sale);
            var lateEnabled = late && SyncService.LateAcceptEnabled;
            rows.Add(new RowVm
            {
                CreatedAt = sale.CreatedAt,
                Kind = kind,
                IsPending = !isFailed,
                IsError = isFailed && !stockFail,
                IsInsufficientStock = stockFail,
                StatusText = late ? LateStatusText(lateState) : unknown ? UnknownStatusText() : KindTitle(kind),
                Note = (lateEnabled && lateState == LateAcceptState.Allowed ? LateHintText(sale) + " " : lateState == LateAcceptState.MaybePosted ? SyncService.MaybePostedText() + " " : "") + (sale.LastError ?? ""),
                RawNote = sale.LastError ?? "",
                TotalText = TryComputeTotalText(sale.CartJson),
                Id = sale.Id,
                QueueId = sale.Id,
                CartJson = sale.CartJson,
                CanSendRow = isFailed && !stockFail && !late && !sale.CheckoutCompleted,
                CanReplenishRow = stockFail && !sale.CheckoutCompleted,
                CanNegativePinRow = CanSellIntoMinusByPin(sale, stockFail), // 2026-12-23 (аудит №5, п. 2; аудит №6, Н-2 — только чистая нехватка по кодам)
                CanCloseRow = isFailed,
                CanMarkPostedRow = maybePosted,
                CanLateAcceptRow = lateEnabled && lateState == LateAcceptState.Allowed,
            });
        }

        _rows = rows;
        RetryButton.IsEnabled = _failedCount > 0;
        BuildFilterChips();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var order = new Dictionary<Kind, int> { [Kind.Failed] = 0, [Kind.Overpaid] = 1, [Kind.Stock] = 2, [Kind.Pending] = 3, [Kind.ShiftNote] = 1, [Kind.Bonus] = 1, [Kind.BelowCost] = 1 };
        var shown = _rows
            .Where(r => _filter is null || r.Kind == _filter)
            .OrderBy(r => r.IsClosed)
            .ThenBy(r => order[r.Kind])
            .ThenByDescending(r => r.CreatedAt)
            .ToList();
        ReceiptsGrid.ItemsSource = shown;
        EmptyText.IsVisible = shown.Count == 0;
        UpdateHint();
    }

    /// <summary>Пояснение над таблицей — что это за записи и что с ними делать (вместо красного «Нечего отправлять повторно»).</summary>
    private void UpdateHint()
    {
        var open = _rows.Count(r => !r.IsClosed);
        string? text = null;
        if (_failedCount > 0)
            text = Tr.T("Эти чеки отклонены сервером по существу: проверьте причину, отправьте заново («Отправить») или закройте без отправки.",
                "Бул чектерди сервер маңызы боюнча четке какты: себебин текшериңиз, кайра жөнөтүңүз («Жөнөтүү») же жөнөтпөй жабыңыз.",
                "The server rejected these receipts on the merits: check the reason, send again (“Send”) or close without sending.",
                "Sunucu bu fişleri esastan reddetti: nedeni kontrol edin, yeniden gönderin (“Gönder”) veya göndermeden kapatın.",
                "Server bu cheklarni mohiyati bo'yicha rad etdi: sababini tekshiring, qayta yuboring («Yuborish») yoki yubormasdan yoping.");
        else if (open > 0)
            text = Tr.T("Сервер не отклонял чеки — повторять нечего. Записи ниже — справка о возвратах и продажах, прошедших нестандартно; операции уже проведены. Когда разобрались — «Закрыть запись».",
                "Сервер чектерди четке каккан жок — кайра жөнөтүүгө эч нерсе жок. Төмөнкү жазуулар — жол-жоболор бузулуп өткөн кайтаруулар менен сатуулар жөнүндө маалымат; операциялар аткарылган. Түшүнгөндөн кийин — «Жазууну жабуу».",
                "The server has not rejected any receipts — nothing to resend. The entries below are a reference for returns and sales that went through non-standardly; the operations are already done. When you have checked them — “Close entry”.",
                "Sunucu fiş reddetmedi — yeniden gönderilecek bir şey yok. Aşağıdakiler standart dışı geçen iade ve satışların kaydıdır; işlemler zaten yapıldı. İnceledikten sonra — “Kaydı kapat”.",
                "Server cheklarni rad etmagan — qayta yuboriladigan narsa yo'q. Quyidagilar nostandart o'tgan qaytarish va sotuvlar haqida ma'lumot; operatsiyalar bajarilgan. Tekshirgach — «Yozuvni yopish».");
        HintText.Text = text ?? "";
        HintText.IsVisible = text is not null;
    }

    private void BuildFilterChips()
    {
        FilterPanel.Children.Clear();
        var open = _rows.Where(r => !r.IsClosed).ToList();
        if (open.Count == 0 && _closedCount == 0)
        {
            FilterPanel.IsVisible = false;
            return;
        }
        FilterPanel.IsVisible = true;
        Button Chip(string text, bool selected, Action onClick)
        {
            // 2026-12-24 (аудит №10, Д3): высота фильтра — как у остальных кнопок (44, для пальца), а не 30
            var b = new Button { Content = text, Margin = new Avalonia.Thickness(0, 0, 8, 6), Padding = new Avalonia.Thickness(12, 4), MinHeight = 44 };
            b.Classes.Add(selected ? "PrimaryActionButton" : "SecondaryActionButton");
            b.Click += (_, _) => onClick();
            return b;
        }
        if (_filter is { } f && open.All(r => r.Kind != f))
            _filter = null; // выбранной причины больше нет (всё закрыто) — показать все
        FilterPanel.Children.Add(Chip(Tr.T($"Все: {open.Count}", $"Баары: {open.Count}", $"All: {open.Count}", $"Tümü: {open.Count}", $"Hammasi: {open.Count}"), _filter is null, () => { _filter = null; BuildFilterChips(); ApplyFilter(); }));
        foreach (var kind in new[] { Kind.Failed, Kind.Overpaid, Kind.ShiftNote, Kind.Bonus, Kind.BelowCost, Kind.Stock, Kind.Pending })
        {
            var count = open.Count(r => r.Kind == kind);
            if (count == 0)
                continue;
            var k = kind;
            FilterPanel.Children.Add(Chip($"{KindTitle(kind)}: {count}", _filter == kind, () => { _filter = k; BuildFilterChips(); ApplyFilter(); }));
        }
        if (_closedCount > 0)
            FilterPanel.Children.Add(Chip(_showClosed
                    ? Tr.T($"Скрыть закрытые ({_closedCount})", $"Жабылгандарды жашыруу ({_closedCount})", $"Hide closed ({_closedCount})", $"Kapalıları gizle ({_closedCount})", $"Yopilganlarni yashirish ({_closedCount})")
                    : Tr.T($"Показать закрытые ({_closedCount})", $"Жабылгандарды көрсөтүү ({_closedCount})", $"Show closed ({_closedCount})", $"Kapalıları göster ({_closedCount})", $"Yopilganlarni ko'rsatish ({_closedCount})"),
                false, () => { _showClosed = !_showClosed; LoadRows(); }));
    }

    /// <summary>2026-12-23 (аудит №6, Н-2): «Провести в минус по PIN» — только при чистой нехватке по сохранённым кодам отказа. Слова «stock»/«остат» в тексте не годятся:
    /// под них попадают reserved_stock и смешанный отказ с expired_batch, а allow_negative_stock снял бы и эти запреты (#0019a).</summary>
    internal static bool CanSellIntoMinusByPin(OfflineSaleEntry sale, bool stockFail) =>
        stockFail && !sale.CheckoutCompleted && !sale.AllowNegativeStock && !sale.IsAutonomous && ServerErrorCodes.IsPureShortage(sale.LastErrorCodes);

    private static bool LooksLikeStockError(string? error) =>
        !string.IsNullOrWhiteSpace(error)
        && (error.Contains("остат", StringComparison.OrdinalIgnoreCase) || error.Contains("не хватило", StringComparison.OrdinalIgnoreCase)
            || error.Contains("insufficient", StringComparison.OrdinalIgnoreCase) || error.Contains("stock", StringComparison.OrdinalIgnoreCase)
            || error.Contains("нет в наличии", StringComparison.OrdinalIgnoreCase));

    /// <summary>2026-10-30 (приёмка): «Оприходовать и отправить» — чек отклонён «не хватило остатка»: по подтверждению владельца товар оприходуется
    /// на недостающее количество (ревизия «итог = нужное количество», один документ на товар, как «Изменить остаток»), затем чек возвращается в очередь.
    /// «Принять в минус» (allow_negative_stock) появится, когда сервер это поддержит (ТЗ Умару, п. 11).</summary>
    private async void ReplenishRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: RowVm row } || !row.CanReplenish || row.QueueId is null)
            return;
        try
        {
            var sale = OfflinePendingSalesStore.TryGetById(row.QueueId);
            if (sale is null)
                return;
            // что нужно оприходовать: количество по каждому товару чека (в единицах склада)
            var need = new Dictionary<string, (string Title, double Qty)>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(sale.CartJson) ? "{}" : sale.CartJson))
            {
                foreach (var line in CartDisplayHelper.EnumerateSaleLineItems(doc.RootElement))
                {
                    var pid = CartDisplayHelper.TryProductId(line);
                    if (string.IsNullOrWhiteSpace(pid))
                        continue;
                    var tile = ProductActions.Find(pid);
                    var q = CartDisplayHelper.LineQuantityInStockUnits(line, tile);
                    need[pid] = need.TryGetValue(pid, out var was) ? (was.Title, was.Qty + q) : (CartDisplayHelper.ItemName(line), q);
                }
            }
            if (need.Count == 0)
            {
                ShowMessage(Tr.T("В чеке нет товаров с известным номером — оприходовать нечего.", "Чекте номери белгилүү товарлар жок — кирешелөөгө эч нерсе жок.", "The receipt has no products with a known id — nothing to receive.", "Fişte kimliği bilinen ürün yok — girişe alınacak bir şey yok.", "Chekda id si ma'lum mahsulot yo'q — kirim qilinadigan narsa yo'q."));
                return;
            }
            var list = string.Join("\n", need.Take(8).Select(n => $"• {n.Value.Title} — {n.Value.Qty:0.###}"));
            if (need.Count > 8)
                list += "\n…";
            if (await PosMessageBox.ShowModalAsync(this,
                    Tr.T($"Оприходовать на складе товары чека от {row.DateText} {row.TimeText} ({row.TotalText}) и отправить чек на сервер?\n\n{list}\n\nОстаток на сервере будет доведён до нужного количества документом ревизии (если его уже хватает — товар не трогается). Затем чек уйдёт в очередь.",
                        $"{row.DateText} {row.TimeText} күнүндөгү чектин ({row.TotalText}) товарларын складга кирешелеп, чекти серверге жөнөтөбүзбү?\n\n{list}\n\nСервердеги калдык ревизия документи менен керектүү санга жеткирилет (жетсе — товарга тийилбейт). Андан кийин чек кезекке кетет.",
                        $"Receive the products of the receipt from {row.DateText} {row.TimeText} ({row.TotalText}) into stock and send the receipt to the server?\n\n{list}\n\nThe server stock is brought up to the needed quantity with a revision document (if it is already enough, the product is not touched). Then the receipt goes to the queue.",
                        $"{row.DateText} {row.TimeText} tarihli fişin ({row.TotalText}) ürünleri depoya girilsin ve fiş sunucuya gönderilsin mi?\n\n{list}\n\nSunucudaki stok, bir sayım belgesiyle gereken miktara getirilir (yeterliyse ürüne dokunulmaz). Sonra fiş kuyruğa gider.",
                        $"{row.DateText} {row.TimeText} dagi chekning ({row.TotalText}) mahsulotlari omborga kirim qilinib, chek serverga yuborilsinmi?\n\n{list}\n\nServerdagi qoldiq inventarizatsiya hujjati bilan kerakli miqdorga yetkaziladi (yetarli bo'lsa — mahsulotga tegilmaydi). Keyin chek navbatga ketadi."),
                    Tr.T("Оприходовать и отправить", "Кирешелеп жөнөтүү", "Receive and send", "Girişe al ve gönder", "Kirim qilib yuborish"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question,
                    confirmText: Tr.T("Оприходовать и отправить", "Кирешелеп жөнөтүү", "Receive and send", "Girişe al ve gönder", "Kirim qilib yuborish"),
                    cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true) != MessageBoxResult.Yes)
                return;

            var who = PosApp.CurrentUserDisplayName;
            var failedProducts = new List<string>();
            foreach (var (pid, item) in need.Select(n => (n.Key, n.Value)))
            {
                double? current = null;
                try
                {
                    var detail = await PosApp.CatalogApi.ProductsDetailAsync(pid).ConfigureAwait(true);
                    if (detail is { } el)
                        current = StockSyncService.ResolveStockQuantity(el, ProductActions.Find(pid)?.MustWeigh ?? false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    PosLogger.Log($"Некорректные чеки: остаток «{item.Title}» не получен: {ex.Message}", "WARNING");
                }
                if (current is null)
                {
                    failedProducts.Add(item.Title);
                    continue;
                }
                if (current.Value >= item.Qty - 0.0005)
                    continue; // уже хватает
                var result = await ProductActions.ChangeStockAsync(pid, null, item.Qty,
                    "Оприходовано для отправки чека, отклонённого «не хватило остатка»", who, expectedCurrent: current).ConfigureAwait(true);
                if (!result.Ok)
                    failedProducts.Add(item.Title + ": " + result.Message);
            }
            if (failedProducts.Count > 0)
            {
                // Чек в очередь не возвращаем: часть товаров не оприходована.
                ShowMessage(Tr.T("Не всё оприходовано, чек не отправлен: ", "Баары кирешеленген жок, чек жөнөтүлгөн жок: ", "Not everything was received, the receipt was not sent: ", "Hepsi girişe alınmadı, fiş gönderilmedi: ", "Hammasi kirim qilinmadi, chek yuborilmadi: ") + string.Join("; ", failedProducts));
                return;
            }
            var ok = OfflinePendingSalesStore.RequeueFailedById(row.QueueId);
            PosLogger.Log($"Некорректные чеки: чек {row.QueueId} — товары оприходованы ({who ?? "—"}), чек возвращён в очередь: {ok}.", "OFFLINE");
            ShowMessage(ok
                ? Tr.T("Товары оприходованы, чек возвращён в очередь. Касса отправит его при ближайшей синхронизации.", "Товарлар кирешеленди, чек кезекке кайтарылды. Касса аны жакынкы синхрондоштурууда жөнөтөт.", "Products received, the receipt is back in the queue. The till will send it at the next sync.", "Ürünler girişe alındı, fiş kuyruğa geri alındı. Kasa bir sonraki senkronizasyonda gönderecek.", "Mahsulotlar kirim qilindi, chek navbatga qaytarildi. Kassa uni keyingi sinxronlashda yuboradi.")
                : Tr.T("Товары оприходованы, но чек уже нельзя вернуть в очередь.", "Товарлар кирешеленди, бирок чекти кезекке кайтаруу мүмкүн эмес.", "Products received, but the receipt can no longer be returned to the queue.", "Ürünler girişe alındı ancak fiş artık kuyruğa alınamıyor.", "Mahsulotlar kirim qilindi, lekin chekni navbatga qaytarib bo'lmaydi."));
            LoadRows();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Оприходование для чека из «Некорректных чеков» не удалось: {ex}", "WARNING");
            ShowMessage(ServerOutageMonitor.FriendlyError(ex));
        }
    }

    /// <summary>2026-12-23 (аудит №5 кассы, п. 2): чек, оформленный в фоне, сервер отклонил «не хватает товара» (продажа в минус выключена). Деньги взяты — провести в минус
    /// можно только по PIN владельца или администратора (тот же PIN и та же проверка на сервере, что у продажи в минус на кассе). После PIN чек возвращается в очередь
    /// с allow_negative_stock и отправляется тем же ключом. PIN нигде не сохраняется.</summary>
    // 2026-12-23: обработчик без async void (храповик FireAndForgetRatchetTests); сбой — в журнал.
    private void NegativePin_Click(object? sender, RoutedEventArgs e)
        => NegativePinAsync(sender).FireAndForget("не принято: провести в минус по PIN");

    private async Task NegativePinAsync(object? sender)
    {
        if (sender is not Control { DataContext: RowVm row } || !row.CanNegativePin || row.QueueId is null || _lateBusy)
            return;
        _lateBusy = true;
        try
        {
            var sale = OfflinePendingSalesStore.TryGetById(row.QueueId);
            if (sale is null || sale.CheckoutCompleted || sale.AllowNegativeStock)
            {
                LoadRows();
                return;
            }
            var reason = Tr.T($"Чек от {row.DateText} {row.TimeText} на {row.TotalText} сервер не принял: на складе не хватает товара. Деньги по чеку взяты. Провести его в минус? Остаток товара станет отрицательным.",
                $"{row.DateText} {row.TimeText} күнүндөгү {row.TotalText} чекти сервер кабыл алган жок: кампада товар жетишсиз. Чек боюнча акча алынган. Аны минуска өткөрөбүзбү? Товардын калдыгы терс болот.",
                $"The server did not accept the receipt from {row.DateText} {row.TimeText} for {row.TotalText}: not enough stock. The money was taken. Post it into negative stock? The stock balance will become negative.",
                $"{row.DateText} {row.TimeText} tarihli {row.TotalText} tutarındaki fişi sunucu kabul etmedi: depoda yeterli ürün yok. Para alındı. Eksi stokla işlensin mi? Ürün bakiyesi eksiye düşecek.",
                $"{row.DateText} {row.TimeText} dagi {row.TotalText} lik chekni server qabul qilmadi: omborda mahsulot yetarli emas. Pul olingan. Uni minusga o'tkazamizmi? Mahsulot qoldig'i manfiy bo'ladi.");
            if (!await NurMarketKassa.AvaloniaHost.Services.ExpiredSaleGuard.AskOwnerPinAsync(reason: reason).ConfigureAwait(true))
                return;
            // 2026-12-23 (аудит №7, Д-2): токен PIN (X-Confirm-Token) — к ключу этого чека, как у основного пути продажи в минус (OwnerPinConfirm).
            // Досылка запускается сразу, пока токен жив (270 с); после попытки SyncService его забывает.
            OwnerPinConfirm.SetForKey(row.QueueId, NurMarketKassa.AvaloniaHost.Services.ExpiredSaleGuard.LastPinToken);
            OfflinePendingSalesStore.Update(row.QueueId, entry => entry.AllowNegativeStock = true);
            var ok = OfflinePendingSalesStore.RequeueFailedById(row.QueueId);
            if (ok)
                App.GetRequiredService<SyncService>().TriggerSyncNowAsync().FireAndForget("досылка чека «в минус по PIN»");
            else
                OwnerPinConfirm.ClearForKey(row.QueueId);
            PosLogger.Log($"Некорректные чеки: чек {row.QueueId} отклонён «не хватает товара» — продажа в минус подтверждена PIN владельца/администратора ({PosApp.CurrentUserDisplayName ?? "—"}), в очередь: {ok}.", "OFFLINE");
            ShowMessage(ok
                ? Tr.T("Чек возвращён в очередь и уйдёт на сервер в минус. Пополните склад приходом.", "Чек кезекке кайтарылды жана серверге минус менен кетет. Кампаны кириш менен толуктаңыз.",
                    "The receipt was returned to the queue and will be sent into negative stock. Top up the stock with a receipt of goods.", "Fiş kuyruğa geri alındı ve sunucuya eksi stokla gönderilecek. Stoğu mal girişiyle tamamlayın.",
                    "Chek navbatga qaytarildi va serverga minus bilan yuboriladi. Omborni kirim bilan to'ldiring.")
                : Tr.T("Чек уже нельзя вернуть в очередь.", "Чекти кезекке кайтаруу мүмкүн эмес.", "The receipt can no longer be returned to the queue.", "Fiş artık kuyruğa geri alınamaz.", "Chekni navbatga qaytarib bo'lmaydi."));
            LoadRows();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Проведение чека в минус по PIN из «Некорректных чеков» не удалось: {ex.GetType().Name}: {ex.Message}", "WARNING");
            ShowMessage(ServerOutageMonitor.FriendlyError(ex));
        }
        finally
        {
            _lateBusy = false;
        }
    }

    /// <summary>«Отправить» в строке: один отклонённый чек обратно в очередь (с вопросом — сервер уже отказал один раз).</summary>
    private async void SendRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: RowVm row } || !row.CanSend)
            return;
        try
        {
            var (reason, _) = ReceiptHistoryService.DescribeUploadError(row.RawNote);
            reason ??= row.RawNote;
            if (reason is { Length: > 200 })
                reason = reason[..200] + "…";
            if (await PosMessageBox.ShowModalAsync(this,
                    Tr.T($"Отправить на сервер чек от {row.DateText} {row.TimeText} на {row.TotalText}?\n\nСервер ответил: {reason}\n\nСервер уже отказал один раз. Отправляйте, только если причина отказа устранена.",
                        $"{row.DateText} {row.TimeText} күнүндөгү {row.TotalText} чекти серверге жөнөтөбүзбү?\n\nСервер жообу: {reason}\n\nСервер бир жолу четке каккан. Четке кагуу себеби жоюлса гана жөнөтүңүз.",
                        $"Send the receipt from {row.DateText} {row.TimeText} for {row.TotalText} to the server?\n\nServer said: {reason}\n\nThe server has already rejected it once. Send only if the reason is fixed.",
                        $"{row.DateText} {row.TimeText} tarihli {row.TotalText} tutarındaki fiş sunucuya gönderilsin mi?\n\nSunucu yanıtı: {reason}\n\nSunucu bunu bir kez reddetti. Yalnızca neden giderildiyse gönderin.",
                        $"{row.DateText} {row.TimeText} dagi {row.TotalText} lik chek serverga yuborilsinmi?\n\nServer javobi: {reason}\n\nServer uni bir marta rad etgan. Faqat sabab bartaraf etilgan bo'lsa yuboring."),
                    Tr.T("Отправить чек", "Чекти жөнөтүү", "Send receipt", "Fişi gönder", "Chekni yuborish"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    confirmText: Tr.T("Отправить", "Жөнөтүү", "Send", "Gönder", "Yuborish"),
                    cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true) != MessageBoxResult.Yes)
                return;
            var ok = row.QueueId is not null && OfflinePendingSalesStore.RequeueFailedById(row.QueueId);
            ShowMessage(ok
                ? Tr.T("Чек возвращён в очередь. Касса отправит его при ближайшей синхронизации.", "Чек кезекке кайтарылды. Касса аны жакынкы синхрондоштурууда жөнөтөт.", "The receipt is back in the queue. The till will send it at the next sync.", "Fiş kuyruğa geri alındı. Kasa bir sonraki senkronizasyonda gönderecek.", "Chek navbatga qaytarildi. Kassa uni keyingi sinxronlashda yuboradi.")
                : Tr.T("Этот чек уже нельзя отправить повторно (он проведён на сервере или не в ошибке).", "Бул чекти кайра жөнөтүүгө болбойт (серверде өткөрүлгөн же катада эмес).", "This receipt can no longer be resent (it is posted on the server or not in error).", "Bu fiş artık yeniden gönderilemez (sunucuda işlendi veya hatada değil).", "Bu chekni qayta yuborib bo'lmaydi (serverda o'tkazilgan yoki xatoda emas)."));
            LoadRows();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отправка чека из «Некорректных чеков» не удалась: {ex}", "WARNING");
            ShowMessage(ServerOutageMonitor.FriendlyError(ex));
        }
    }

    /// <summary>«Закрыть» в строке: запись (справка о проведённой операции) или отклонённый чек закрываются без отправки — с подтверждением,
    /// причиной и строкой в журнале кассы.</summary>
    private async void CloseRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: RowVm row } || !row.CanClose)
            return;
        try
        {
            var queue = row.QueueId is not null;
            var reason = queue
                ? Tr.T("Закрыто вручную без отправки: чек на сервер не отправляется", "Кол менен жөнөтүүсүз жабылды: чек серверге жөнөтүлбөйт", "Closed manually without sending: the receipt is not sent to the server", "Elle göndermeden kapatıldı: fiş sunucuya gönderilmez", "Qo'lda yubormasdan yopildi: chek serverga yuborilmaydi")
                : Tr.T("Разобрано: операция уже проведена, повторять нечего", "Каралды: операция аткарылган, кайталоого эч нерсе жок", "Reviewed: the operation is already done, nothing to repeat", "İncelendi: işlem zaten yapıldı, tekrarlanacak bir şey yok", "Ko'rib chiqildi: operatsiya bajarilgan, takrorlash kerak emas");
            var text = queue
                ? Tr.T($"Закрыть чек от {row.DateText} {row.TimeText} на {row.TotalText} без отправки?\n\nНа сервере этой продажи НЕ появится, хотя деньги по ней приняты в кассе: убедитесь, что это учтено (например, оформлена вручную на сайте).\n\nПричина запишется в журнал: {reason}.",
                    $"{row.DateText} {row.TimeText} күнүндөгү {row.TotalText} чекти жөнөтпөй жабабызбы?\n\nСерверде бул сатуу ЧЫГАБАЙТ, бирок акча кассада кабыл алынган: муну эске алыңыз (мисалы, сайтта кол менен жасалган).\n\nСебеп журналга жазылат: {reason}.",
                    $"Close the receipt from {row.DateText} {row.TimeText} for {row.TotalText} without sending?\n\nThis sale will NOT appear on the server although the money was taken at the till: make sure this is accounted for (for example, entered by hand on the website).\n\nThe reason is written to the log: {reason}.",
                    $"{row.DateText} {row.TimeText} tarihli {row.TotalText} tutarındaki fiş göndermeden kapatılsın mı?\n\nPara kasada alınmasına rağmen bu satış sunucuda GÖRÜNMEYECEK: bunun hesaba katıldığından emin olun (örneğin sitede elle girildi).\n\nNeden günlüğe yazılır: {reason}.",
                    $"{row.DateText} {row.TimeText} dagi {row.TotalText} lik chek yubormasdan yopilsinmi?\n\nPul kassada olingan bo'lsa ham bu sotuv serverda PAYDO BO'LMAYDI: buni hisobga olganingizga ishonch hosil qiling (masalan, saytda qo'lda kiritilgan).\n\nSabab jurnalga yoziladi: {reason}.")
                : Tr.T($"Закрыть запись от {row.DateText} {row.TimeText} ({row.StatusText})?\n\nЭто справка о проведённой операции — на сервер ничего не отправляется. Запись скроется из списка (вернуть: «Показать закрытые»).",
                    $"{row.DateText} {row.TimeText} жазуусун ({row.StatusText}) жабабызбы?\n\nБул аткарылган операция жөнүндө маалымат — серверге эч нерсе жөнөтүлбөйт. Жазуу тизмеден жашырылат («Жабылгандарды көрсөтүү» менен кайтарылат).",
                    $"Close the entry from {row.DateText} {row.TimeText} ({row.StatusText})?\n\nThis is a reference about an operation that is already done — nothing is sent to the server. The entry is hidden from the list (bring it back with “Show closed”).",
                    $"{row.DateText} {row.TimeText} kaydı ({row.StatusText}) kapatılsın mı?\n\nBu, yapılmış bir işlemin kaydıdır — sunucuya bir şey gönderilmez. Kayıt listeden gizlenir (“Kapalıları göster” ile geri gelir).",
                    $"{row.DateText} {row.TimeText} yozuvi ({row.StatusText}) yopilsinmi?\n\nBu bajarilgan operatsiya haqidagi ma'lumot — serverga hech narsa yuborilmaydi. Yozuv ro'yxatdan yashiriladi («Yopilganlarni ko'rsatish» bilan qaytariladi).");
            if (await PosMessageBox.ShowModalAsync(this,
                    text,
                    queue ? Tr.T("Закрыть без отправки", "Жөнөтпөй жабуу", "Close without sending", "Göndermeden kapat", "Yubormasdan yopish") : Tr.T("Закрыть запись", "Жазууну жабуу", "Close entry", "Kaydı kapat", "Yozuvni yopish"),
                    MessageBoxButton.YesNo, queue ? MessageBoxImage.Warning : MessageBoxImage.Question,
                    confirmText: queue ? Tr.T("Закрыть без отправки", "Жөнөтпөй жабуу", "Close without sending", "Göndermeden kapat", "Yubormasdan yopish") : Tr.T("Закрыть запись", "Жазууну жабуу", "Close entry", "Kaydı kapat", "Yozuvni yopish"),
                    cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true) != MessageBoxResult.Yes)
                return;
            var who = PosApp.CurrentUserDisplayName;
            // 2026-12-25 (аудит кассы №17, п. 2): «продано в минус без PIN» кассир закрывает только по PIN владельца/администратора — иначе след для владельца гаснет без его ведома.
            if (!queue && IrregularReceiptEntry.CloseNeedsOwnerPin(row.Tag))
            {
                var pinReason = Tr.T("Эту запись (продажа в минус без PIN) закрывает только владелец или администратор.",
                    "Бул жазууну (PINсиз минуска сатуу) ээси же администратор гана жабат.",
                    "Only the owner or an administrator can close this entry (sale into negative stock without PIN).",
                    "Bu kaydı (PIN olmadan eksiye satış) yalnızca sahip veya yönetici kapatabilir.",
                    "Bu yozuvni (PIN siz minusga sotuv) faqat egasi yoki administrator yopadi.");
                if (!await NurMarketKassa.AvaloniaHost.Services.ExpiredSaleGuard.AskOwnerPinAsync(reason: pinReason).ConfigureAwait(true))
                {
                    PosLogger.Log($"Некорректные чеки: запись «продано без PIN» {row.EntryId} не закрыта — PIN владельца/администратора не введён ({who ?? "—"}).", "INFO");
                    return;
                }
                who = (who ?? "—") + " (PIN владельца/администратора)";
            }
            if (queue)
                OfflinePendingSalesStore.CloseWithoutSending(row.QueueId!, reason);
            else if (row.EntryId is not null)
                IrregularReceiptsStore.Close(row.EntryId, reason, who);
            ErrorText.IsVisible = false;
            LoadRows();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Закрытие записи «Некорректных чеков» не удалось: {ex}", "WARNING");
            ShowMessage(ServerOutageMonitor.FriendlyError(ex));
        }
    }

    // ── 2026-11-01 (К-06, продолжение): «Провести по PIN владельца» — чек из очереди старше 7 суток (SyncService.LateAccept.cs). ──

    private static string UnknownStatusText() => Tr.T("Исход неизвестен — сверьте с сайтом", "Натыйжасы белгисиз — сайт менен салыштырыңыз", "Outcome unknown — check the website", "Sonuç belirsiz — siteyle karşılaştırın", "Natijasi noma'lum — sayt bilan solishtiring");

    /// <summary>2026-12-07 (ревью денег): «Проведён на сервере» — кассир сверил с «Продажами» на сайте и видит продажу. Чек считается проведённым (наличные уже в остатке сервера, баллы остаются и уходят,
    /// запись снимается), а не «закрытым без отправки» (то снимает баллы и считает, что продажи нет). Номер продажи кассе неизвестен — возврат по такому чеку ищется на сервере.</summary>
    private async void MarkPosted_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: RowVm row } || !row.CanMarkPosted || row.QueueId is null)
            return;
        try
        {
            var reason = Tr.T("Проведён на сервере: кассир сверил с «Продажами» на сайте, повторная отправка не нужна", "Серверде өткөрүлгөн: кассир сайттагы «Сатуулар» менен салыштырды, кайра жөнөтүү керек эмес",
                "Posted on the server: the cashier checked “Sales” on the website, no resending needed", "Sunucuda işlendi: kasiyer sitedeki «Satışlar» ile karşılaştırdı, yeniden göndermeye gerek yok", "Serverda o'tkazilgan: kassir saytdagi «Sotuvlar» bilan solishtirdi, qayta yuborish shart emas");
            if (await PosMessageBox.ShowModalAsync(this,
                    Tr.T($"Отметить чек от {row.DateText} {row.TimeText} на {row.TotalText} как проведённый на сервере?\n\nНажимайте, только если эта продажа уже есть в «Продажах» на сайте. Чек не будет отправлен повторно, баллы по нему сохранятся.\n\nЕсли продажи на сайте нет — закройте окно и нажмите «Отправить» (или проведите чек вручную).",
                        $"{row.DateText} {row.TimeText} күнүндөгү {row.TotalText} чекти серверде өткөрүлгөн деп белгилейбизби?\n\nБул сатуу сайттагы «Сатууларда» бар болсо гана басыңыз. Чек кайра жөнөтүлбөйт, ал боюнча упайлар сакталат.\n\nСайтта сатуу жок болсо — терезени жаап, «Жөнөтүү» баскычын басыңыз (же чекти кол менен өткөрүңүз).",
                        $"Mark the receipt from {row.DateText} {row.TimeText} for {row.TotalText} as posted on the server?\n\nPress only if this sale is already in “Sales” on the website. The receipt will not be sent again, its points are kept.\n\nIf the sale is not on the website, close the window and press “Send” (or post the receipt by hand).",
                        $"{row.DateText} {row.TimeText} tarihli {row.TotalText} tutarındaki fiş sunucuda işlendi olarak işaretlensin mi?\n\nYalnızca bu satış sitedeki «Satışlar»da zaten varsa basın. Fiş tekrar gönderilmez, puanları korunur.\n\nSatış sitede yoksa pencereyi kapatıp «Gönder»e basın (veya fişi elle işleyin).",
                        $"{row.DateText} {row.TimeText} dagi {row.TotalText} lik chek serverda o'tkazilgan deb belgilansinmi?\n\nFaqat bu sotuv saytdagi «Sotuvlar»da allaqachon bo'lsa bosing. Chek qayta yuborilmaydi, uning ballari saqlanadi.\n\nSotuv saytda bo'lmasa — oynani yopib, «Yuborish»ni bosing (yoki chekni qo'lda o'tkazing)."),
                    Tr.T("Проведён на сервере", "Серверде өткөрүлгөн", "Posted on the server", "Sunucuda işlendi", "Serverda o'tkazilgan"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question,
                    confirmText: Tr.T("Да, проведён", "Ооба, өткөрүлгөн", "Yes, posted", "Evet, işlendi", "Ha, o'tkazilgan"),
                    cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true) != MessageBoxResult.Yes)
                return;
            OfflinePendingSalesStore.MarkPostedOnServer(row.QueueId, null, reason);
            ErrorText.IsVisible = false;
            LoadRows();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отметка «Проведён на сервере» в «Некорректных чеках» не удалась: {ex}", "WARNING");
            ShowMessage(ServerOutageMonitor.FriendlyError(ex));
        }
    }

    private static string LateStatusText(LateAcceptState state) => state == LateAcceptState.MaybePosted
        ? Tr.T("Возможно, уже проведён — сверьте в «Чеках»", "Өткөрүлүп калган болушу мүмкүн — «Чектерден» салыштырыңыз", "May already be posted — check “Receipts”", "Zaten işlenmiş olabilir — «Fişler»i kontrol edin", "Allaqachon o'tkazilgan bo'lishi mumkin — «Cheklar»ni tekshiring")
        : state == LateAcceptState.TooOld
        ? Tr.T("Старше 90 суток", "90 суткадан эски", "Older than 90 days", "90 günden eski", "90 kundan eski")
        : Tr.T("Старше 7 суток — ждёт подтверждения", "7 суткадан эски — ырастоо күтүүдө", "Older than 7 days — awaiting confirmation", "7 günden eski — onay bekliyor", "7 kundan eski — tasdiqlashni kutmoqda");

    private static string LateHintText(OfflineSaleEntry sale)
    {
        var date = sale.CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        // 2026-12-28: без «нужен PIN» — PIN у компании может быть не задан, тогда чек уходит без него.
        return Tr.T($"Чек будет проведён с датой продажи {date}.",
            $"Чек сатуу датасы {date} менен өткөрүлөт.",
            $"The receipt will be posted with the sale date {date}.",
            $"Fiş {date} satış tarihiyle işlenecek.",
            $"Chek {date} sotuv sanasi bilan o'tkaziladi.");
    }

    private bool _lateBusy;

    /// <summary>Вид чека до ввода PIN: дата продажи, сумма, оплата, состав.</summary>
    private static string LateReceiptSummary(OfflineSaleEntry sale)
    {
        var lines = new List<string>
        {
            Tr.T("Дата продажи: ", "Сатуу датасы: ", "Sale date: ", "Satış tarihi: ", "Sotuv sanasi: ") + sale.CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
            Tr.T("Сумма: ", "Сумма: ", "Total: ", "Tutar: ", "Summa: ") + TryComputeTotalText(sale.CartJson),
            Tr.T("Оплата: ", "Төлөм: ", "Payment: ", "Ödeme: ", "To'lov: ") + (string.IsNullOrWhiteSpace(sale.PaymentMethod) ? "—" : sale.PaymentMethod)
                + (string.IsNullOrWhiteSpace(sale.CashReceived) ? "" : " (" + Tr.T("получено ", "алынды ", "received ", "alındı ", "olindi ") + sale.CashReceived + ")"),
        };
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(sale.CartJson) ? "{}" : sale.CartJson);
            var items = CartDisplayHelper.EnumerateSaleLineItems(doc.RootElement).ToList();
            foreach (var line in items.Take(10))
                lines.Add($"• {CartDisplayHelper.ItemName(line)} — {CartDisplayHelper.LineQuantity(line):0.###} × {CartDisplayHelper.UnitPrice(line):N2} = {CartDisplayHelper.LineTotal(line)}");
            if (items.Count > 10)
                lines.Add("…");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // состав не разобран — показываем то, что есть
        }
        return string.Join("\n", lines);
    }

    /// <summary>«Провести старый чек»: показ чека → ввод PIN, если он задан (3 попытки, затем пауза 30 с) → отправка с настоящей датой продажи и accept_late.
    /// PIN нигде не сохраняется и не пишется в журнал.</summary>
    private async void LateAccept_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: RowVm row } || !row.CanLateAccept || row.QueueId is null || _lateBusy)
            return;
        _lateBusy = true;
        try
        {
            var sync = App.GetRequiredService<SyncService>();
            var sale = OfflinePendingSalesStore.TryGetById(row.QueueId);
            if (sale is null)
            {
                LoadRows();
                return;
            }
            if (SyncService.GetLateAcceptState(sale) != LateAcceptState.Allowed)
            {
                ShowMessage(Tr.T("Этот чек нельзя провести по PIN: он старше 90 суток или уже обработан. Остаётся «Закрыть без отправки».",
                    "Бул чекти PIN менен өткөрүүгө болбойт: ал 90 суткадан эски же иштетилген. «Жөнөтпөй жабуу» калат.",
                    "This receipt cannot be posted with a PIN: it is older than 90 days or already handled. “Close without sending” remains.",
                    "Bu fiş PIN ile işlenemez: 90 günden eski veya zaten işlendi. «Göndermeden kapat» kalır.",
                    "Bu chekni PIN bilan o'tkazib bo'lmaydi: 90 kundan eski yoki allaqachon ishlangan. «Yubormasdan yopish» qoladi."));
                LoadRows();
                return;
            }

            // 2026-12-28 (владелец: «PIN не задан, а всё равно просит»): has_pin=false — ни окна PIN, ни слов про PIN, только подтверждение отправки.
            var pinMissing = await sync.OwnerPinIsSetAsync().ConfigureAwait(true) == false;
            var saleDate = sale.CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

            // 1) Чек целиком — до PIN.
            if (await PosMessageBox.ShowModalAsync(this,
                    LateHintText(sale) + "\n\n" + LateReceiptSummary(sale)
                    + "\n\n" + Tr.T("Деньги по чеку приняты в кассе; на сервере продажи пока нет. Проводите, если данные верные.",
                        "Чек боюнча акча кассада алынган; серверде сатуу азырынча жок. Маалыматтар туура болсо өткөрүңүз.",
                        "The money was taken at the till; the sale is not on the server yet. Post it if the data is correct.",
                        "Para kasada alındı; satış henüz sunucuda yok. Veriler doğruysa işleyin.",
                        "Pul kassada olingan; sotuv hali serverda yo'q. Ma'lumotlar to'g'ri bo'lsa o'tkazing."),
                    pinMissing
                        ? Tr.T($"Отправить чек с датой {saleDate}", $"Чекти {saleDate} датасы менен жөнөтүү", $"Send the receipt dated {saleDate}", $"{saleDate} tarihli fişi gönder", $"Chekni {saleDate} sanasi bilan yuborish")
                        : Tr.T("Провести по PIN владельца", "Ээсинин PIN коду менен өткөрүү", "Post with the owner PIN", "Sahip PIN'iyle işle", "Egasining PIN i bilan o'tkazish"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question,
                    confirmText: pinMissing ? Tr.T("Отправить", "Жөнөтүү", "Send", "Gönder", "Yuborish") : Tr.T("Ввести PIN", "PIN киргизүү", "Enter PIN", "PIN gir", "PIN kiritish"),
                    cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true) != MessageBoxResult.Yes)
                return;

            // 2) PIN владельца (существующее окно ввода кода; сама проверка — на сервере).
            async Task<LatePinResult?> AskPinAsync()
            {
                var prompts = App.GetRequiredService<NurMarketKassa.Core.Contracts.IUserPrompts>();
                var info = Tr.T("Введите PIN владельца (не пароль от входа).", "Ээсинин PIN кодун киргизиңиз (кирүү сырсөзү эмес).", "Enter the owner PIN (not the login password).", "Sahip PIN'ini girin (giriş şifresi değil).", "Egasining PIN kodini kiriting (kirish paroli emas).");
                while (true)
                {
                    var wait = SyncService.LatePinLockSecondsLeft;
                    if (wait > 0)
                    {
                        ShowMessage(Tr.T($"Слишком много неверных PIN. Подождите {wait} с и повторите.", $"PIN өтө көп жолу туура эмес киргизилди. {wait} с күтүп, кайталаңыз.", $"Too many incorrect PINs. Wait {wait} s and try again.", $"Çok fazla yanlış PIN. {wait} sn bekleyip tekrar deneyin.", $"PIN juda ko'p marta noto'g'ri kiritildi. {wait} s kutib, qayta urining."));
                        return null;
                    }
                    string? entered = null;
                    var granted = await prompts.ConfirmWithCodeAsync(
                        Tr.T("PIN владельца", "Ээсинин PIN коду", "Owner PIN", "Sahip PIN'i", "Egasining PIN kodi"),
                        info,
                        code => { entered = code?.Trim(); return !string.IsNullOrEmpty(entered); }).ConfigureAwait(true);
                    if (!granted || string.IsNullOrEmpty(entered))
                        return null;
                    var verified = await sync.VerifyOwnerPinForLateAsync(entered).ConfigureAwait(true);
                    entered = null;
                    switch (verified.Status)
                    {
                        case LatePinStatus.Ok:
                            return verified;
                        case LatePinStatus.Wrong:
                            info = verified.Message;
                            break;
                        default:
                            if (verified.PinNotSet)
                                return verified; // 2026-12-28: PIN не задан — отправим без него
                            ShowMessage(verified.Message);
                            return null;
                    }
                }
            }

            var approval = await SyncService.ApproveLateAsync(pinMissing, AskPinAsync).ConfigureAwait(true);
            if (approval is null)
                return;

            // 3) Отправка с датой продажи и accept_late тем же ключом.
            ErrorText.IsVisible = false;
            var result = await sync.SendLateAcceptedAsync(row.QueueId, approval.Token, PosApp.CurrentUserDisplayName, pinNotSet: approval.PinNotSet).ConfigureAwait(true);
            ShowMessage(result.Message);
            LoadRows();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Проведение старого чека по PIN владельца не удалось: {ex.GetType().Name}: {ex.Message}", "WARNING");
            ShowMessage(ServerOutageMonitor.FriendlyError(ex));
        }
        finally
        {
            _lateBusy = false;
        }
    }

    private static string Som => Tr.T("сом", "сом", "som", "som", "so'm");

    // 2026-10-20 (живой аудит кассы, К18): «387 378,89 сом» (MoneyText) вместо «387378.89 сом» и «931 сом» без копеек.
    private static string FormatMoney(double value) => MoneyText.Som(value);

    /// <summary>Сумма чека для строки грида — считаем из уже сохранённого локального CartJson
    /// (тот же разбор, что и в SalesWindow.ShowReceiptDetailsByIdAsync), сеть не нужна.</summary>
    private static string TryComputeTotalText(string cartJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
            decimal total = 0;
            foreach (var line in CartDisplayHelper.EnumerateSaleLineItems(doc.RootElement))
            {
                var totalStr = CartDisplayHelper.LineTotal(line);
                if (decimal.TryParse(totalStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var lineTotal))
                    total += lineTotal;
            }
            return MoneyText.Som(total);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>«Посмотреть» для локального (ещё не синхронизированного) чека — по определению
    /// экрана "Некорректные чеки" здесь ВСЕГДА локальные записи (см. класс doc-comment), поэтому
    /// в отличие от SalesWindow.ShowReceiptDetailsByIdAsync тут нет ветки похода на сервер.</summary>
    private void View_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: RowVm row } || !row.CanView)
            return;

        // 2026-10-30: у записи без чека (возврат больше положенного, продажа при нулевом остатке без снимка) — подробности: кто, когда, что записано.
        if (!row.HasCart)
        {
            var details = new List<string>
            {
                row.StatusText,
                $"{row.DateText} {row.TimeText}" + (string.IsNullOrWhiteSpace(row.Cashier) ? "" : " · " + StaffNames.Show(row.Cashier)),
                new string('-', 24),
            };
            details.AddRange((row.RawNote ?? "").Split(new[] { ". ", "; " }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim().TrimEnd('.') + "."));
            details.Add(Tr.T("Сумма расхождения: ", "Айырма суммасы: ", "Difference: ", "Fark: ", "Farq: ") + row.TotalText);
            PopupTitle.Text = row.StatusText;
            PopupItemsControl.ItemsSource = details;
            PopupPrintButton.IsVisible = false;
            ReceiptDetailsPopup.IsOpen = true;
            ErrorText.IsVisible = false;
            return;
        }
        PopupPrintButton.IsVisible = true;

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(row.CartJson) ? "{}" : row.CartJson);
            var json = doc.RootElement.Clone();

            var items = new List<string>();
            decimal previewTotal = 0;
            foreach (var line in CartDisplayHelper.EnumerateSaleLineItems(json))
            {
                var name = CartDisplayHelper.ItemName(line);
                var qty = CartDisplayHelper.LineQuantity(line);
                var unitPrice = CartDisplayHelper.UnitPrice(line);
                var lineTotalStr = CartDisplayHelper.LineTotal(line);
                if (decimal.TryParse(lineTotalStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var lineTotal))
                    previewTotal += lineTotal;
                items.Add($"• {name} — {qty:0.###} × {unitPrice:N2} = {lineTotalStr}");
            }
            items.Add(new string('-', 24));
            items.Add(Tr.T($"ИТОГО: {previewTotal:N2} сом", $"ЖЫЙЫНТЫК: {previewTotal:N2} сом", $"TOTAL: {previewTotal:N2} som", $"TOPLAM: {previewTotal:N2} som", $"JAMI: {previewTotal:N2} so'm"));

            _currentReceiptJson = json;
            _currentReceiptTitle = Tr.T("Чек (офлайн)", "Чек (офлайн)", "Receipt (offline)", "Fiş (çevrimdışı)", "Chek (oflayn)")
                + " " + ReadableNames.NoNumber(row.CreatedAt.LocalDateTime); // 2026-12-05: у чека без связи ещё нет номера — не обрезок служебного кода
            PopupTitle.Text = _currentReceiptTitle;
            PopupItemsControl.ItemsSource = items;
            ReceiptDetailsPopup.IsOpen = true;
            ErrorText.IsVisible = false;
        }
        catch (Exception ex)
        {
            ErrorText.Text = Tr.T("Не удалось загрузить детали чека: ", "Чектин чоо-жайын жүктөө мүмкүн болгон жок: ", "Could not load the receipt details: ", "Fiş ayrıntıları yüklenemedi: ", "Chek tafsilotlarini yuklab bo'lmadi: ") + ServerOutageMonitor.FriendlyError(ex);
            ErrorText.IsVisible = true;
        }
    }

    private async void PrintReceiptAgain_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var lines = new List<string> { _currentReceiptTitle, new string('-', 24) };

            decimal total = 0;
            foreach (var line in CartDisplayHelper.EnumerateSaleLineItems(_currentReceiptJson))
            {
                var name = CartDisplayHelper.ItemName(line);
                var qty = (decimal)CartDisplayHelper.LineQuantity(line);
                var price = (decimal)CartDisplayHelper.UnitPrice(line);
                var lineTotalStr = CartDisplayHelper.LineTotal(line);
                if (!decimal.TryParse(lineTotalStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var lineTotal))
                    lineTotal = qty * price;
                total += lineTotal;
                lines.Add(name);
                lines.Add($"  {qty} x {price:N2} = {lineTotal:N2}");
            }

            lines.Add(new string('-', 24));
            lines.Add($"ИТОГО: {total:N2} сом");
            lines.Add("ПОВТОРНАЯ ПЕЧАТЬ");
            lines.Add(DateTime.Now.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture));

            // В фоне: медленный принтер не подвешивает окно.
            var text = string.Join("\n", lines);
            await System.Threading.Tasks.Task.Run(() => ReceiptPrintService.PrintReceipt("{}", receiptText: text)).ConfigureAwait(true);
            ErrorText.IsVisible = false;
        }
        catch (Exception ex)
        {
            ErrorText.Text = Tr.T("Не удалось напечатать чек: ", "Чекти басып чыгаруу мүмкүн болгон жок: ", "Could not print the receipt: ", "Fiş yazdırılamadı: ", "Chekni chop etib bo'lmadi: ") + ServerOutageMonitor.FriendlyError(ex);
            ErrorText.IsVisible = true;
        }
    }

    private void CloseReceiptDetails_Click(object? sender, RoutedEventArgs e) => ReceiptDetailsPopup.IsOpen = false;

    /// <summary>2026-12-24 (аудит №10, У1/А1): «⋯» в строке — остальные действия чека меню (пункты по 44 px). Пункт вызывает тот же обработчик, что и кнопка
    /// (обработчики берут строку из DataContext отправителя).</summary>
    private void MoreRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RowVm row } anchor || row.More.Count == 0)
            return;
        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var action in row.More)
        {
            var item = new MenuItem { Header = row.LabelOf(action), MinHeight = 44, DataContext = row };
            EventHandler<RoutedEventArgs> handler = action switch
            {
                RowAction.Send => SendRow_Click,
                RowAction.Replenish => ReplenishRow_Click,
                RowAction.NegativePin => NegativePin_Click,
                RowAction.LateAccept => LateAccept_Click,
                RowAction.View => View_Click,
                RowAction.MarkPosted => MarkPosted_Click,
                _ => CloseRow_Click,
            };
            item.Click += handler;
            flyout.Items.Add(item);
        }
        flyout.ShowAt(anchor);
    }

    /// <summary>2026-12-24 (аудит №10): действия строки по важности — первое доступное стоит кнопкой, остальные уходят в «⋯».</summary>
    private enum RowAction { Send, Replenish, NegativePin, LateAccept, View, MarkPosted, Close }

    private JsonElement _currentReceiptJson;
    private string _currentReceiptTitle = "";

    private sealed class RowVm
    {
        public System.DateTimeOffset CreatedAt { get; set; }
        public string DateText => CreatedAt.LocalDateTime.ToString("dd.MM", CultureInfo.InvariantCulture);
        public string TimeText => CreatedAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        public Kind Kind { get; set; }
        public bool IsPending { get; set; }
        public bool IsError { get; set; }
        public bool IsInsufficientStock { get; set; }
        public string StatusText { get; set; } = "";
        public string Note { get; set; } = "";
        public string RawNote { get; set; } = "";
        public string TotalText { get; set; } = "";
        public string? Id { get; set; }
        /// <summary>Id очереди офлайн-продаж (только у строк-чеков очереди).</summary>
        public string? QueueId { get; set; }
        /// <summary>Id записи журнала «Некорректные чеки» (только у записей журнала).</summary>
        public string? EntryId { get; set; }
        /// <summary>2026-12-25 (аудит кассы №17, п. 2): метка записи журнала (sold_without_pin закрывается только владельцем/админом или по PIN).</summary>
        public string? Tag { get; set; }
        public string? CartJson { get; set; }
        public string? Cashier { get; set; }
        public bool IsClosed { get; set; }
        public bool CanSendRow { get; set; }
        public bool CanReplenishRow { get; set; }
        public bool CanCloseRow { get; set; }
        public bool CanMarkPostedRow { get; set; }
        public bool CanMarkPosted => CanMarkPostedRow && !IsClosed;
        public string MarkPostedText => Tr.T("Проведён на сервере", "Серверде өткөрүлгөн", "Posted on the server", "Sunucuda işlendi", "Serverda o'tkazilgan");
        public bool CanLateAcceptRow { get; set; }
        public bool CanLateAccept => CanLateAcceptRow;
        public string LateAcceptText => Tr.T("Провести старый чек", "Эски чекти өткөрүү", "Post the old receipt", "Eski fişi işle", "Eski chekni o'tkazish"); // 2026-12-28: без «по PIN» — он может быть не задан
        public bool HasCart => !string.IsNullOrEmpty(Id) && !string.IsNullOrEmpty(CartJson) && CartJson != "{}";
        public bool CanView => HasCart || !string.IsNullOrWhiteSpace(RawNote);
        public bool CanSend => CanSendRow;
        public bool CanReplenish => CanReplenishRow;
        // 2026-12-23 (аудит №5 кассы, п. 2): «Провести по PIN владельца» у чека, отклонённого «не хватает товара».
        public bool CanNegativePinRow { get; set; }
        public bool CanNegativePin => CanNegativePinRow && !IsClosed;
        public string NegativePinText => Tr.T("Провести в минус по PIN", "PIN менен минуска өткөрүү", "Post into negative with PIN", "PIN ile eksiye işle", "PIN bilan minusga o'tkazish");
        public string ReplenishText => Tr.T("Оприходовать и отправить", "Кирешелеп жөнөтүү", "Receive and send", "Girişe al ve gönder", "Kirim qilib yuborish");
        public bool CanClose => !IsClosed && (CanCloseRow || EntryId is not null);
        public string ViewText => HasCart
            ? Tr.T("Показать чек", "Чекти көрсөтүү", "Show receipt", "Fişi göster", "Chekni ko'rsatish")
            : Tr.T("Подробнее", "Толугураак", "Details", "Ayrıntılar", "Batafsil");
        public string SendText => Tr.T("Отправить", "Жөнөтүү", "Send", "Gönder", "Yuborish");

        // 2026-12-24 (аудит №10, У1/А1): в строке — одно главное действие, остальные — в меню «⋯»
        private IEnumerable<RowAction> Available()
        {
            if (CanSend) yield return RowAction.Send;
            if (CanReplenish) yield return RowAction.Replenish;
            if (CanNegativePin) yield return RowAction.NegativePin;
            if (CanLateAccept) yield return RowAction.LateAccept;
            if (CanView) yield return RowAction.View;
            if (CanMarkPosted) yield return RowAction.MarkPosted;
            if (CanClose) yield return RowAction.Close;
        }
        private RowAction? Primary => Available().Select(a => (RowAction?)a).FirstOrDefault();
        public List<RowAction> More => Available().Skip(1).ToList();
        public bool ShowSend => Primary == RowAction.Send;
        public bool ShowReplenish => Primary == RowAction.Replenish;
        public bool ShowNegativePin => Primary == RowAction.NegativePin;
        public bool ShowLateAccept => Primary == RowAction.LateAccept;
        public bool ShowView => Primary == RowAction.View;
        public bool ShowMarkPosted => Primary == RowAction.MarkPosted;
        public bool ShowClose => Primary == RowAction.Close;
        public bool HasMore => More.Count > 0;
        public string MoreTip => string.Join("\n", More.Select(LabelOf));
        public string MoreName => Tr.T("Ещё действия", "Дагы аракеттер", "More actions", "Diğer işlemler", "Boshqa amallar");
        public string LabelOf(RowAction action) => action switch
        {
            RowAction.Send => SendText,
            RowAction.Replenish => ReplenishText,
            RowAction.NegativePin => NegativePinText,
            RowAction.LateAccept => LateAcceptText,
            RowAction.View => ViewText,
            RowAction.MarkPosted => MarkPostedText,
            _ => CloseText,
        };
        public string CloseText => QueueId is not null
            ? Tr.T("Закрыть без отправки", "Жөнөтпөй жабуу", "Close without sending", "Göndermeden kapat", "Yubormasdan yopish")
            : Tr.T("Проверено", "Текшерилди", "Reviewed", "İncelendi", "Tekshirildi");
    }
}
