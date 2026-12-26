using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

public partial class ShiftDetailsDialog : Window
{
    public bool? DialogResult { get; set; }
    private ShiftModel? _shift;

    /// <summary>2026-09-27, жалоба владельца «медленно открывает отчёты / Z-отчёт на смене».
    /// Окно показывается сразу с тем, что уже известно, а сервер догружается в фоне:
    /// цифры смены сверяются одним запросом этой смены (~0,3 с, см. RefreshFromServerAsync),
    /// чеки смены для плиток начинают грузиться заранее и одни на все плитки.
    /// false — не сверять: отчёт закрытия смены собран из ответа самого закрытия (MainWindow).</summary>
    public bool RefreshFromServer { get; init; } = true;

    /// <summary>2026-10-30 (приёмка кассы 1.17.65): отчёт собран из данных кассы (смена закрыта без связи, ответа сервера нет). Сервер о продажах смены
    /// ещё не знает (чеки в очереди), поэтому его цифры не подгружаются: они подменили бы полные данные кассы заниженными. Пересоздать отчёт по данным сервера —
    /// «Смены» → эта смена, после отправки очереди и закрытия смены на сервере.</summary>
    public bool LocalReport { get; init; }

    /// <summary>2026-11-27 (живой проход, A — деньги): Z сразу после закрытия, а сервер на само закрытие не ответил — цифры предварительные (итоги сервера до закрытия
    /// или данные кассы). Окно пишет «данные уточняются после синхронизации», само повторяет запрос отчёта смены и, когда сервер отдаст отчёт ЗАКРЫТОЙ смены,
    /// перерисовывается по нему (тот же отчёт видит владелец); «Печать» после этого печатает уже серверные цифры.</summary>
    public bool Provisional { get; init; }

    /// <summary>2026-11-27 (A): отчёт смены сервера, полученный окном «Закрыть смену» до закрытия, — его цифры продаж, возвратов, долгов и внесений полнее журнала кассы.
    /// «В ящике должно быть» при этом остаётся из окна закрытия (с ним кассир сверял пересчёт), пока не придёт отчёт закрытой смены.</summary>
    public ServerShiftReport? PreCloseReport { get; init; }

    /// <summary>Отчёт всё ещё предварительный (для тестов и журнала).</summary>
    public bool IsProvisional => _provisional;

    /// <summary>2026-11-27 (A): пауза между повторами запроса отчёта закрытой смены и число повторов (~5 мин); тесты ставят короче.</summary>
    public static TimeSpan ProvisionalRetryDelay { get; set; } = TimeSpan.FromSeconds(15);
    public static int ProvisionalRetryAttempts { get; set; } = 20;

    private bool _provisional;
    private bool _localMode;

    private readonly CancellationTokenSource _cts = new();
    private Task<List<ShiftReportData.ShiftSale>>? _saleRows;
    private Task? _pendingDebt;
    private double _serverDiscounts;

    /// <summary>2026-09-28, доработка NurCRM (BE-10): отчёт смены с сервера одним запросом —
    /// выручка, оплаты (смешанная раздельно), долг, скидки, возвраты, внесения/изъятия, ожидаемый
    /// остаток. Пока он есть, цифры окна и печати — из него; локальные счётчики кассы остаются
    /// запасом на случай, когда сервера нет (офлайн-смена, нет связи).</summary>
    private ServerShiftReport? _report;
    private Task<ServerShiftReport?>? _reportTask;

    /// <summary>Возвраты смены по списку возвратов сервера — пока сам отчёт их не считает
    /// (у возвратов на сервере пустое поле shift, см. NurCrmReportsApi.ReturnsForShiftAsync).</summary>
    private (int Count, decimal Sum)? _serverShiftReturns;

    /// <summary>Отчёт смены с сервера, который окно загрузило при открытии (null — сервера нет).</summary>
    public Task<ServerShiftReport?> ServerReportTask => _reportTask ?? Task.FromResult<ServerShiftReport?>(null);

    public ShiftDetailsDialog()
    {
        InitializeComponent();
        InitTabs(); // 2026-12-05 (карточка смены вкладками) — ShiftDetailsDialog.Tabs.cs
        Opened += (_, _) => OnOpened();
        Closed += (_, _) => _cts.Cancel();
        // 2026-09-30: «Товары за смену» догружаются после открытия, и окно растёт вниз от места,
        // куда его поставили при открытии, — нижний край с кнопками уходил за экран. После каждого
        // изменения размера окно снова ужимается до экрана кассы и сдвигается, если вылезло.
        SizeChanged += (_, _) => this.FitToKassaScreen();
    }

    /// <summary>2026-10-22 (аудит 1.17.59, П-Д): заголовок «X-отчёт» (Title, заданный снаружи) доходил только до панели задач, а в шапке
    /// оболочки стояло «Просмотр смены» — переносим Title в шапку.</summary>
    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty && Content is ModalShell shell && change.NewValue is string t && !string.IsNullOrWhiteSpace(t))
            shell.Title = t;
    }

    public ShiftDetailsDialog(object? model) : this()
    {
        if (model is ShiftModel shift)
            BindShift(shift);
    }

    public ShiftDetailsDialog(ShiftModel shift) : this() => BindShift(shift);

    private void OnOpened()
    {
        _provisional = Provisional;
        _localMode = LocalReport;
        // 2026-11-27 (A): итоги сервера до закрытия — сразу в окно (выручка, долг, возвраты, внесения — как у владельца), не журнал кассы.
        if (PreCloseReport is { } preClose && _report is null && _shift is not null)
        {
            _report = preClose;
            BindShift(_shift);
        }
        if (_provisional)
            ShowProvisionalNote();
        _opened = true;

        if (LocalReport)
        {
            // 2026-10-30: цифры — из данных кассы, с сервера ничего не подгружаем; «Товары за смену» — по локальной истории кассы.
            _serverProductsFailed = true;
            if (_shift is { IsActive: true } open)
                BindShift(open); // 2026-12-05: X по данным кассы — перерисовать без «Ещё не на сервере» (конструктор рисовал до LocalReport)
            if (!_provisional)
            {
                LocalDataNote.Text = AppMode.OwnerSectionsInKassa && !AppMode.IsOwner
                    ? Tr.T("Данные этой кассы (автономный режим).", "Ушул кассанын маалыматтары (автономдуу режим).", "Data from this till (autonomous mode).",
                        "Bu kasanın verileri (otonom mod).", "Shu kassa ma'lumotlari (avtonom rejim).")
                    : Tr.T("Данные по кассе без связи; сверка с сервером после отправки.",
                    "Байланышсыз касса маалыматтары боюнча; серверге жөнөткөндөн кийин салыштырылат.",
                    "Till data without a connection; reconciled with the server after sending.",
                    "Bağlantısız kasa verileri; gönderimden sonra sunucuyla karşılaştırılır.",
                    "Aloqasiz kassa ma'lumotlari; yuborilgandan keyin server bilan solishtiriladi.");
                LocalDataNote.IsVisible = true;
            }
            if (_shift is { } local)
            {
                BindShiftProducts(local);
                // 2026-11-27 (A): серверная смена — ждём отчёт закрытой смены и заменяем им данные кассы.
                if (_provisional && IsServerShift(local.Id))
                    _ = RefreshProvisionalAsync(local.Id, null);
            }
            StartTabsAfterOpen();
            return;
        }

        if (_shift is not { } shift || !IsServerShift(shift.Id))
        {
            StartTabsAfterOpen();
            return;
        }

        // Список продаж смены нужен любой плитке «Продажи/Наличные/…» — к нажатию он уже здесь.
        SaleRows();
        _ = ShowServerDiscountsAsync();
        // «Товары за смену» — с сервера, по тем же чекам смены (2026-09-28).
        _ = LoadServerProductsAsync();
        // Отчёт смены сервера — и для отчёта закрытия (RefreshFromServer=false): после закрытия
        // он уже с пересчитанной суммой и расхождением, а внесения/возвраты касса сама не знает,
        // если их делали на другом компьютере.
        _reportTask = LoadServerReportAsync(shift.Id);
        _rentalsTask = LoadRentalsAsync(shift);
        if (RefreshFromServer)
            _ = RefreshFromServerAsync(shift.Id);
        if (_provisional)
            _ = RefreshProvisionalAsync(shift.Id, _reportTask);
        StartTabsAfterOpen(); // после отчёта смены: сравнение и выбранная вкладка ждут именно его
    }

    /// <summary>2026-11-27 (A): пометка «предварительно» над цифрами Z.</summary>
    private void ShowProvisionalNote()
    {
        LocalDataNote.Text = Tr.T("Предварительно: сервер ещё не подтвердил закрытие смены. Данные уточняются после синхронизации — отчёт обновится сам.",
            "Алдын ала: сервер сменанын жабылышын азырынча ырастай элек. Маалыматтар синхрондоштуруудан кийин такталат — отчёт өзү жаңырат.",
            "Preliminary: the server has not confirmed the shift close yet. The figures are refined after syncing — the report will update itself.",
            "Ön bilgi: sunucu vardiya kapanışını henüz onaylamadı. Veriler senkronizasyondan sonra netleşir — rapor kendiliğinden güncellenir.",
            "Dastlabki: server smena yopilishini hali tasdiqlamadi. Ma'lumotlar sinxronlashdan keyin aniqlanadi — hisobot o'zi yangilanadi.");
        LocalDataNote.IsVisible = true;
    }

    /// <summary>2026-11-27 (A): повторяет запрос отчёта смены, пока сервер не отдаст отчёт закрытой смены (или окно не закроют / не кончатся повторы).</summary>
    private async Task RefreshProvisionalAsync(string shiftId, Task<ServerShiftReport?>? first)
    {
        try
        {
            if (first is not null)
                await first.ConfigureAwait(true);
            for (var i = 0; i < ProvisionalRetryAttempts && _provisional && !_cts.IsCancellationRequested; i++)
            {
                await Task.Delay(ProvisionalRetryDelay, _cts.Token).ConfigureAwait(true);
                var next = LoadServerReportAsync(shiftId);
                _reportTask = next;
                await next.ConfigureAwait(true);
            }
            if (_provisional && !_cts.IsCancellationRequested)
                PosLogger.Log($"Z смены {shiftId}: сервер так и не отдал отчёт закрытой смены — в окне остались предварительные цифры (полный Z — «Смены» → эта смена).", "SHIFTS");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Z смены {shiftId}: обновление предварительного отчёта прервано: {ex.Message}", "SHIFTS");
        }
    }

    /// <summary>2026-11-27 (A): сервер отдал отчёт закрытой смены — отчёт окончательный (цифры те же, что у владельца).</summary>
    private void FinishProvisional()
    {
        _provisional = false;
        var wasLocal = _localMode;
        _localMode = false;
        LocalDataNote.Text = Tr.T("Цифры обновлены по данным сервера.", "Сандар сервердин маалыматы боюнча жаңыртылды.", "Figures updated from the server data.",
            "Rakamlar sunucu verilerine göre güncellendi.", "Raqamlar server ma'lumotlari bo'yicha yangilandi.");
        LocalDataNote.IsVisible = true;
        PosLogger.Log($"Z смены {_shift?.Id}: пришёл отчёт закрытой смены с сервера — предварительные цифры заменены.", "SHIFTS");
        if (wasLocal)
        {
            _serverProductsFailed = false;
            SaleRows();
            _ = LoadServerProductsAsync();
            _ = ShowServerDiscountsAsync();
            if (_shift is { } closed)
                _rentalsTask = LoadRentalsAsync(closed);
        }
    }

    /// <summary>2026-11-27 (A, code-review): отчёт окончательный только при явном «закрыта» (или есть время закрытия/пересчёт) — пустой статус старого сервера закрытой сменой не считается.</summary>
    private static bool IsClosedOnServer(ServerShiftReport report) =>
        string.Equals(report.Status, "closed", StringComparison.OrdinalIgnoreCase) || report.ClosedAt is not null || report.CountedCash is not null;

    private Task<RentalShiftSummary?>? _rentalsTask;

    /// <summary>2026-11-27: изъятия смены по статьям расхода из движений денег сервера (null — не загружались или сервер не ответил).</summary>
    private double? _serverExpenseArticles;

    /// <summary>2026-11-27 (живой проход 27.11, «Расход» у владельца «—»): статьи расхода изъятий смены — с сервера; пришло — плитки перерисовываются.</summary>
    private async Task LoadServerExpenseArticlesAsync(string shiftId)
    {
        if (!IsServerShift(shiftId))
            return;
        try
        {
            var sum = await ServerAnswerWait.ForegroundAsync("cashflows/shift", t => CashArticles.ShiftWithdrawalExpensesAsync(shiftId, t), _cts.Token).ConfigureAwait(true);
            if (sum is null || _cts.IsCancellationRequested || _shift is not { } shown || shown.Id != shiftId)
                return;
            _serverExpenseArticles = sum;
            BindExtraTotals(shown.Id, shown.ExpenseTotal);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт смены: статьи изъятий с сервера не прочитаны: {ex.Message}", "SHIFTS");
        }
    }

    /// <summary>2026-10-04, клиент: «на Z-отчёт — информацию об аренде». Прокат за время смены (сервер NurCRM).</summary>
    private async Task<RentalShiftSummary?> LoadRentalsAsync(ShiftModel shift)
    {
        if (TelegramAssistant.RentalsLoader is not { } loader)
            return null;
        try
        {
            // 2026-11-03 (С-11, аудит «зависание при медленном сервере»): прокат с сервера — не дольше 8 с; не успели — отчёт без проката (данные кассы).
            var all = await ServerAnswerWait.ForegroundAsync("rentals", t => loader(null, t), _cts.Token).ConfigureAwait(true);
            var summary = RentalShiftSummary.Compute(all, shift.OpenedAt, shift.ClosedAt);
            if (_cts.IsCancellationRequested || summary.IsEmpty)
                return null;
            RentalsText.Text = summary.DisplayText();
            RentalsPanel.IsVisible = true;
            return summary;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт смены: прокат не загружен: {ex.Message}", "SHIFTS");
            return null;
        }
    }

    /// <summary>Загружает отчёт смены сервера (BE-10) и перерисовывает окно по нему.</summary>
    private async Task<ServerShiftReport?> LoadServerReportAsync(string shiftId)
    {
        try
        {
            // 2026-11-03 (С-11): отчёт сервера и возвраты — не дольше 8 с каждый (раньше до 55 + 55 с и «Печать» ждала их); не успели — данные кассы, сервер не ответил.
            var report = await ServerAnswerWait.ForegroundAsync("reports/shift", t => NurCrmReportsApi.GetShiftReportAsync(shiftId, t), _cts.Token).ConfigureAwait(true);
            if (report is null || _cts.IsCancellationRequested || _shift is null)
                return report;
            // 2026-11-27 (A): Z из данных кассы — отчёт ОТКРЫТОЙ ещё на сервере смены не подставляем (чеки могут быть в очереди, цифры сервера были бы занижены).
            if (_localMode && !IsClosedOnServer(report))
                return report;

            _report = report;
            var finished = _provisional && IsClosedOnServer(report);
            if (finished)
                FinishProvisional();
            BindShift(_shift);
            if (finished)
                ReloadTabs(); // 2026-12-05: уже открытые вкладки и сравнение — по окончательному отчёту

            // Возвраты смены: пока сервер не пишет смену возврата, returns_total в отчёте 0 —
            // досчитываем по списку возвратов сервера (кассир смены, время смены).
            if (report.ReturnsTotal <= 0m)
            {
                _serverShiftReturns = await ServerAnswerWait.ForegroundAsync("reports/returns", t => NurCrmReportsApi.ReturnsForShiftAsync(report, t), _cts.Token).ConfigureAwait(true);
                if (!_cts.IsCancellationRequested && _shift is { } shown)
                    BindExtraTotals(shown.Id, shown.ExpenseTotal);
            }

            // 2026-11-27: изъятия есть, а статей в журнале этой кассы нет (программа владельца, другая касса) — статьи расхода из движений смены сервера.
            if (report.Withdrawals > 0m && _serverExpenseArticles is null
                && ShiftCashOperationsStore.ArticleSumsForShift(shiftId, withdrawal: true).Count == 0)
                await LoadServerExpenseArticlesAsync(shiftId).ConfigureAwait(true);

            return report;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт смены: отчёт сервера не применён: {ex.Message}", "SHIFTS");
            return null;
        }
    }

    /// <summary>Смена, открытая без связи, на сервере не существует — спрашивать о ней нечего.</summary>
    private static bool IsServerShift(string? id) =>
        !string.IsNullOrWhiteSpace(id) && !id.StartsWith("offline-", StringComparison.OrdinalIgnoreCase);

    /// <summary>Чеки смены без товаров — одни на все плитки этого окна; после ошибки — заново.</summary>
    private Task<List<ShiftReportData.ShiftSale>> SaleRows()
    {
        if (_saleRows is null || _saleRows.IsFaulted || _saleRows.IsCanceled)
        {
            _saleRows = ShiftReportData.LoadSaleRowsAsync(_shift!.Id, _shift.OpenedAt, _shift.ClosedAt, _cts.Token);
            // Ошибку заранее начатой загрузки плитка покажет сама; здесь — только в журнал.
            _saleRows.ContinueWith(
                t => PosLogger.Log($"Отчёт смены: чеки смены не загружены: {t.Exception?.GetBaseException().Message}", "SHIFTS"),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        return _saleRows;
    }

    /// <summary>Сверка цифр с сервером одним запросом этой смены. Окно могло открыться по
    /// снимку списка смен, скачанному минуты назад (ShiftHistoryService.LoadAsync), а у
    /// открытой смены за это время могли пройти продажи. Долг сервер не присылает — его
    /// уточняет код, открывший окно (RefreshDebtDisplay), поэтому он не трогается.</summary>
    private async Task RefreshFromServerAsync(string shiftId)
    {
        var entry = await ShiftHistoryService.LoadOneAsync(shiftId, _cts.Token).ConfigureAwait(true);
        if (entry is null || _cts.IsCancellationRequested || _shift is not { } shown)
            return;

        var fresh = ShiftModel.FromEntry(entry);
        fresh.DebtSales = shown.DebtSales;
        BindShift(fresh);
    }

    private sealed record ShiftProductRow(string Name, string QuantityText, string RevenueText);

    /// <summary>2026-09-28: «Товары за смену» серверной смены — с сервера (позиции продаж смены,
    /// см. ShiftProductsSummary); null — ещё не загружены или сервер недоступен.</summary>
    private ShiftProductsSummary.Result? _serverProducts;

    /// <summary>Сервер не дал товары смены — показываем локальную историю с пометкой.</summary>
    private bool _serverProductsFailed;

    /// <summary>2026-09-28: товары смены с сервера. Раньше список считался только по локальной
    /// истории кассы за время смены и расходился с выручкой (смена d723b36b: 2 930 против
    /// 2 534,50 — чужие чеки того же времени, офлайн-чек дважды, скидка сервера, см.
    /// ShiftProductsSummary). Локальная история — запасом, если сервер не ответил.</summary>
    private async Task LoadServerProductsAsync()
    {
        try
        {
            var sales = await SaleRows().ConfigureAwait(true);
            var result = await ShiftReportData.LoadProductsAsync(sales, _cts.Token).ConfigureAwait(true);
            if (_cts.IsCancellationRequested)
                return;
            _serverProducts = result;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт смены: товары смены с сервера не получены, показываю историю кассы: {ex.Message}", "SHIFTS");
            _serverProductsFailed = true;
        }

        if (_shift is { } shown)
            BindShiftProducts(shown);
    }

    /// <summary>Товары за смену, по убыванию выручки: у серверной смены — с сервера, иначе (и если
    /// сервер не ответил) — из локальной истории продаж за время смены.</summary>
    private void BindShiftProducts(ShiftModel shift)
    {
        if (IsServerShift(shift.Id) && !_serverProductsFailed)
        {
            // Пока товары с сервера грузятся, список не показываем: локальные цифры, сменившиеся
            // через секунду на другие, только сбивали бы с толку.
            if (_serverProducts is { } fromServer)
                ShowServerProducts(fromServer);
            return;
        }

        if (shift.OpenedAt is not { } opened)
            return;

        try
        {
            var until = (shift.ClosedAt ?? DateTime.Now).ToUniversalTime();
            var rows = NurMarketKassa.Services.SoldLineItemsStore
                .LoadWithPriceSince(opened.ToUniversalTime(), until)
                .GroupBy(l => string.IsNullOrWhiteSpace(l.ProductId) ? l.ProductName : l.ProductId)
                .Select(g => (Name: g.First().ProductName, Qty: g.Sum(l => l.Quantity), Revenue: g.Sum(l => l.Quantity * l.UnitPrice)))
                .OrderByDescending(r => r.Revenue)
                .ToList();
            if (rows.Count == 0)
                return;

            var totalQty = rows.Sum(r => r.Qty);
            ShiftProductsTitle.Text = Tr.T($"Товары за смену: {rows.Count} поз., {totalQty:0.###} ед.",
                $"Сменадагы товарлар: {rows.Count} поз., {totalQty:0.###} бирд.",
                $"Products this shift: {rows.Count} item(s), {totalQty:0.###} unit(s)",
                $"Vardiyadaki ürünler: {rows.Count} kalem, {totalQty:0.###} birim",
                $"Smenadagi mahsulotlar: {rows.Count} ta pozitsiya, {totalQty:0.###} birlik");
            ShiftProductsList.ItemsSource = rows
                .Select(r => new ShiftProductRow(r.Name, $"{r.Qty:0.###}", $"{r.Revenue:N2} {Som}"))
                .ToList();
            // 2026-09-28: локальная история — только запас (смена без связи или сервер не ответил):
            // в ней чеки всех касс за это время и офлайн-чеки, поэтому сумма может не совпасть.
            ShiftProductsNote.Text = Tr.T("По истории этой кассы: сервер недоступен, сумма может не совпасть с выручкой.",
                "Ушул кассанын тарыхы боюнча: сервер жеткиликсиз, сумма түшкөн акчага дал келбеши мүмкүн.",
                "From this till's history: the server is unavailable, the sum may differ from revenue.",
                "Bu kasanın geçmişine göre: sunucuya ulaşılamıyor, toplam ciroyla uyuşmayabilir.",
                "Shu kassa tarixi bo'yicha: server mavjud emas, summa tushumga mos kelmasligi mumkin.");
            ShiftProductsNote.IsVisible = true;
            ShiftProductsPanel.IsVisible = true;
        }
        catch (Exception ex)
        {
            NurMarketKassa.Services.PosLogger.Log($"Shift details: products list skipped: {ex.Message}", "SHIFTS");
        }
    }

    /// <summary>2026-09-28: товары смены с сервера и итог под заголовком: сумма строк (уже со
    /// скидками на строку) минус скидка на чек = выручка смены; долг и возвраты — отдельно.</summary>
    private void ShowServerProducts(ShiftProductsSummary.Result result)
    {
        if (result.Rows.Count == 0)
        {
            ShiftProductsPanel.IsVisible = false;
            return;
        }

        var count = result.Rows.Count;
        var totalQty = result.Rows.Sum(r => r.Quantity);
        ShiftProductsTitle.Text = Tr.T($"Товары за смену: {count} поз., {totalQty:0.###} ед.",
            $"Сменадагы товарлар: {count} поз., {totalQty:0.###} бирд.",
            $"Products this shift: {count} item(s), {totalQty:0.###} unit(s)",
            $"Vardiyadaki ürünler: {count} kalem, {totalQty:0.###} birim",
            $"Smenadagi mahsulotlar: {count} ta pozitsiya, {totalQty:0.###} birlik");
        ShiftProductsList.ItemsSource = result.Rows
            .Select(r => new ShiftProductRow(r.Name, $"{r.Quantity:0.###}", $"{r.Revenue:N2} {Som}"))
            .ToList();

        var lines = $"{result.LinesTotal:N2}";
        var discount = $"{result.OrderDiscount:N2}";
        var total = $"{result.SalesTotal:N2}";
        // 2026-10-23 (аудит Б-8): выборка — те же статусы, что в выручке сайта (paid/partially_returned), долговой чек в ней есть; подпись говорит как есть.
        ShiftProductsNote.Text = result.OrderDiscount > 0.005m
            ? Tr.T($"По товарам {lines} − скидка на чек {discount} = {total} {Som}. Чеки в долг входят, как в выручке смены; возвраты не входят.",
                $"Товарлар боюнча {lines} − чекке арзандатуу {discount} = {total} {Som}. Карызга чектер сменанын түшүмүндөгүдөй кирет; кайтаруулар кирбейт.",
                $"Products {lines} − receipt discount {discount} = {total} {Som}. Credit receipts are included, as in the shift revenue; returns are not.",
                $"Ürünler {lines} − fiş indirimi {discount} = {total} {Som}. Veresiye fişler vardiya cirosundaki gibi dahildir; iadeler dahil değildir.",
                $"Mahsulotlar {lines} − chekka chegirma {discount} = {total} {Som}. Qarzga cheklar smena tushumidagidek kiradi; qaytarishlar kirmaydi.")
            : Tr.T($"Итого по товарам: {total} {Som}. Чеки в долг входят, как в выручке смены; возвраты не входят.",
                $"Товарлар боюнча жыйынтык: {total} {Som}. Карызга чектер сменанын түшүмүндөгүдөй кирет; кайтаруулар кирбейт.",
                $"Products total: {total} {Som}. Credit receipts are included, as in the shift revenue; returns are not.",
                $"Ürünler toplamı: {total} {Som}. Veresiye fişler vardiya cirosundaki gibi dahildir; iadeler dahil değildir.",
                $"Mahsulotlar bo'yicha jami: {total} {Som}. Qarzga cheklar smena tushumidagidek kiradi; qaytarishlar kirmaydi.");
        ShiftProductsNote.IsVisible = true;
        ShiftProductsPanel.IsVisible = true;
    }

    private void BindShift(ShiftModel shift)
    {
        // 2026-09-28: цифры — из отчёта смены сервера, если он уже пришёл (см. _report); смена,
        // пришедшая позже (RefreshFromServerAsync), тоже показывается с его цифрами.
        if (_report is { } report)
            shift = report.ApplyTo(shift, keepShiftExpected: _provisional); // 2026-11-27 (A): пока отчёт предварительный — «в ящике должно быть» из окна закрытия
        _shift = shift;
        BindShiftProducts(shift);
        // 2026-12-05 (владелец: служебные номера заменить на понятное): «Смена от дд.мм чч:мм» вместо обрезка кода; подпись поля скрыта, чтобы слово «Смена» не повторялось.
        ShiftNumberLabel.IsVisible = false;
        ShiftNumberText.Text = ReadableNames.Shift(shift.OpenedAt);
        OpenedAtText.Text = shift.OpenedAt?.ToString("dd.MM.yyyy HH:mm") ?? "—";
        ClosedAtText.Text = shift.ClosedAt?.ToString("dd.MM.yyyy HH:mm") ?? "—";
        // 2026-10-23 (аудит, круг 8, В-7): после закрытия смены «Кассир: —». Если имени в смене нет, а смена своя (активная на этой кассе,
        // только что закрытая — отчёт собран из ответа закрытия, или кассир отчёта сервера = текущий) — берём имя текущего кассира.
        var cashierName = shift.Cashier;
        if (string.IsNullOrWhiteSpace(cashierName) || cashierName.Trim() == "—")
        {
            var current = NurMarketKassa.PosApp.CurrentUserDisplayName;
            var isOwn = !RefreshFromServer
                || string.Equals(shift.Id, NurMarketKassa.PosApp.ActiveShiftId, StringComparison.OrdinalIgnoreCase)
                || (_report?.CashierId is { Length: > 0 } reportCashier
                    && string.Equals(reportCashier, NurMarketKassa.PosApp.CurrentUserId, StringComparison.OrdinalIgnoreCase));
            cashierName = isOwn && !string.IsNullOrWhiteSpace(current) ? current : "—";
        }
        CashierText.Text = cashierName;
        // Статус приходит данными («Открыта»/«Закрыта» или open/closed) — на экран на языке программы.
        var rawStatus = shift.Status ?? "";
        StatusText.Text = rawStatus.Length == 0 ? "—"
            : rawStatus.Contains("Закрыт", StringComparison.OrdinalIgnoreCase) || rawStatus.Contains("closed", StringComparison.OrdinalIgnoreCase)
                ? Tr.T("Закрыта", "Жабык", "Closed", "Kapalı", "Yopiq")
            // 2026-10-27 (Н-12): «Активна» (так ShiftHistoryService помечает открытую смену) в X-отчёте оставалось по-русски на всех языках.
            : rawStatus.Contains("Активн", StringComparison.OrdinalIgnoreCase) || rawStatus.Contains("active", StringComparison.OrdinalIgnoreCase)
                ? Tr.T("Активна", "Активдүү", "Active", "Aktif", "Faol")
            : rawStatus.Contains("Открыт", StringComparison.OrdinalIgnoreCase) || rawStatus.Contains("open", StringComparison.OrdinalIgnoreCase)
                ? Tr.T("Открыта", "Ачык", "Open", "Açık", "Ochiq")
            : rawStatus;
        // 2026-10-23 (аудит К5, п. 3): выручка — без продаж в долг (как «Сводка» владельца и сайт); долговые продажи — строкой ниже.
        RevenueText.Text = $"{shift.RevenueNoDebt:N2} {Som}";
        CreditSalesText.IsVisible = shift.CreditSales > 0m;
        // 2026-12-05: в списке смен «Выручка с долгом», здесь без долга — называем второе число, чтобы они не казались расхождением.
        CreditSalesText.Text = Tr.T($"Продажи в долг: {shift.CreditSales:N2} {Som}. Вместе с ними — {shift.Revenue:N2} {Som}: это «Выручка с долгом» в списке смен.",
            $"Карызга сатуулар: {shift.CreditSales:N2} {Som}. Алар менен бирге — {shift.Revenue:N2} {Som}: бул сменалар тизмесиндеги «Түшүм + карыз».",
            $"Credit sales: {shift.CreditSales:N2} {Som}. Together with them — {shift.Revenue:N2} {Som}: this is “Revenue (incl. debt)” in the shift list.",
            $"Veresiye satışlar: {shift.CreditSales:N2} {Som}. Onlarla birlikte — {shift.Revenue:N2} {Som}: vardiya listesindeki «Ciro (borç dahil)» budur.",
            $"Qarzga sotuvlar: {shift.CreditSales:N2} {Som}. Ular bilan birga — {shift.Revenue:N2} {Som}: bu smenalar ro'yxatidagi «Tushum (qarz bilan)».");
        SalesCountText.Text = shift.SalesCount?.ToString() ?? "—";
        CashText.Text = shift.CashSales is { } cash ? $"{cash:N2} {Som}" : "—";
        CardText.Text = shift.NonCashSales is { } card ? $"{card:N2} {Som}" : "—";
        SetDebtText(shift.DebtSales); // 2026-10-22 (аудит 1.17.59, П-Д): нулевой долг — не красной плиткой

        // Смешанная оплата: её наличная часть уже в «Наличных», безналичная — в «Безналичных»;
        // строкой ниже — сколько из них пришло смешанной (раньше сервер разбивки не хранил и
        // смешанная целиком уходила в безнал).
        var mixedCash = _report?.MixedCash ?? 0m;
        var mixedCard = _report?.MixedCard ?? 0m;
        // 2026-10-04, стресс-тест (К4): «Наличные»/«Безналичные» теперь с предоплатой долга, как в окне
        // закрытия смены и у сервера (ServerShiftReport.ApplyTo), — сама предоплата видна отдельной
        // строкой под плиткой, а не теряется внутри суммы.
        var prepaidCash = _report?.DebtPrepaymentsCash ?? 0m;
        var prepaidCard = _report?.DebtPrepaymentsNonCash ?? 0m;
        CashMixedText.IsVisible = mixedCash > 0m || prepaidCash > 0m;
        CashMixedText.Text = SubLines(mixedCash, prepaidCash);
        // 2026-11-28 (безнал в отчётах): под плиткой «Безналичные» — и способы безнала сервера (by_payment), если их больше одного или есть смешанная/предоплата.
        var cardMethods = ShiftPaymentReportLines.NonCashMethods(_report);
        var cardSub = SubLines(mixedCard, prepaidCard);
        if (cardMethods.Count >= 2 || (cardMethods.Count == 1 && cardSub.Length > 0))
            cardSub = string.Join(Environment.NewLine, cardMethods.Select(m => $"{ShiftPaymentReportLines.MethodLabel(m.Key)}: {m.Amount:N2}"))
                      + (cardSub.Length > 0 ? Environment.NewLine + cardSub : "");
        CardMixedText.IsVisible = cardSub.Length > 0;
        CardMixedText.Text = cardSub;

        BindExtraTotals(shift.Id, shift.ExpenseTotal);

        // Внесения и изъятия — с сервера (он знает и о сделанных на других компьютерах), без
        // отчёта сервера — как раньше, по журналу этой кассы.
        var (deposits, withdrawals) = _report is { } fromServer
            ? (fromServer.Deposits, fromServer.Withdrawals)
            : ShiftCashOperationsStore.SumsForShift(shift.Id);
        CashOpsPanel.IsVisible = deposits > 0m || withdrawals > 0m;
        // 2026-11-27 (живой проход): общий форматтер и знак «−» как в строках ниже (было «-30,00» дефисом рядом с «−30,00»).
        DepositsText.Text = $"+{MoneyText.Amount(deposits)} {Som}";
        WithdrawalsText.Text = $"−{MoneyText.Amount(withdrawals)} {Som}";

        // 2026-10-23 (аудит Б-8): «в ящике должно быть / факт / расхождение» — формула та же, что в печатном Z-отчёте ниже.
        // Фактическая сумма известна только у закрытой смены; у открытой (X-отчёт) показываем ожидаемую и «ещё не пересчитано».
        DrawerNotOnServerText.IsVisible = false;
        _drawerDiff = null;
        BreakdownNoDataText.IsVisible = shift.OpeningCash is null;
        if (shift.OpeningCash is null)
            DrawerBreakdown.IsVisible = false;
        if (shift.OpeningCash is { } drawerOpening)
        {
            // 2026-10-27 (аудит кассы, С-7): запасная формула (нет ожидаемой суммы сервера) раньше не знала внесений, оплат долгов
            // и наличных возвратов — Z и X расходились с окном закрытия. Теперь одна формула (ShiftDrawerMath).
            var cashReturnsForExpected = ReturnsForExpected(shift, _report, _serverShiftReturns);
            var drawerExpected = ServerExpectedWithFix(shift)
                ?? FallbackExpected(shift, _report, drawerOpening, deposits, withdrawals, cashReturnsForExpected);
            DrawerExpectedLabel.Text = Tr.T("В ящике должно быть", "Кассада болушу керек", "Should be in the drawer", "Çekmecede olması gereken", "Qutida bo'lishi kerak");
            DrawerActualLabel.Text = Tr.T("Факт", "Чындыгында", "Actual", "Gerçek", "Haqiqatda");
            DrawerDiffLabel.Text = Tr.T("Расхождение", "Айырма", "Difference", "Fark", "Farq");
            DrawerExpectedText.Text = $"{drawerExpected:N2} {Som}";
            // 2026-12-26 (живая проверка кассы, К9): «В ящике должно быть 19 810,80» при продажах 0 выглядело ошибкой — под суммой коротко, из чего она: начальная сумма и наличные возвраты.
            DrawerExpectedHint.Text = ExpectedHint(drawerOpening, cashReturnsForExpected);
            DrawerExpectedHint.IsVisible = DrawerExpectedHint.Text.Length > 0;
            // 2026-10-27 (ревью, См-4): запасная формула вычитает только НАЛИЧНЫЕ возвраты; раскладка получала все (ReturnsTotal), и при безналичном
            // возврате строки не давали итог (лишняя «Корректировка»). Без суммы сервера в раскладку идёт та же наличная часть, что и в итог.
            DrawerBreakdownBuilder.Fill(this, DrawerBreakdown, drawerOpening, shift.CashSales ?? 0m,
                // 2026-12-05: без отчёта сервера — оплаты долгов из журнала кассы, как в печати и в «в ящике должно быть» (было 0 и «Корректировка»).
                _report?.DebtPaymentsCash ?? (decimal)ShiftEventsStore.TotalsForShift(shift.Id).GetValueOrDefault(ShiftEventsStore.KindDebtPayment), deposits, withdrawals,
                // 2026-11-01 (Ж-07): и с суммой сервера в раскладку — наличная часть возвратов (раньше все способы: «Возвраты −12 / Корректировка +12»).
                cashReturnsForExpected, drawerExpected,
                previousShiftReturns: ShiftEventsStore.ReturnTotalsForShift(shift.Id).PrevCash, // 2026-11-13 (проверка денег, п. 7): сторно возврата прошлой смены — отдельной строкой
                otherShiftOut: _report?.ReturnsOtherShiftParts.Out ?? 0m, otherShiftBack: _report?.ReturnsOtherShiftParts.Back ?? 0m, // 2026-11-28 (ответ Умара): возвраты по чекам других смен
                restLabel: Tr.T("Корректировка: прочее / не объяснено (по данным сервера)", "Оңдоо: башка / түшүндүрүлгөн эмес (сервер маалыматы боюнча)", // 2026-12-05
                    "Adjustment: other / unexplained (server data)", "Düzeltme: diğer / açıklanamayan (sunucu verisi)", "Tuzatish: boshqa / tushuntirilmagan (server ma'lumoti)"),
                // 2026-12-05: плитка «Возвраты» теперь на другой вкладке — не «выше».
                cashOnlyNote: Tr.T("Здесь только наличные. Чек, полностью возвращённый наличными, показан и в продажах, и в возвратах — на «В ящике должно быть» это не влияет. Возвраты на карту и в счёт долга сюда не входят (они на вкладке «Возвраты»).",
                    "Бул жерде накталай гана. Толугу менен накталай кайтарылган чек сатууларда да, кайтарууларда да көрсөтүлөт — «Кассада болушу керек» өзгөрбөйт. Картага жана карызга эсептелген кайтаруулар бул жерде жок («Кайтаруулар» бөлүмүндө).",
                    "Cash only. A receipt fully returned in cash appears in both sales and returns — this does not change “Should be in the drawer”. Returns to card and against debt are not included here (see the “Returns” tab).",
                    "Burada yalnızca nakit. Tamamen nakit iade edilen fiş hem satışlarda hem iadelerde görünür — «Çekmecede olması gereken» değişmez. Karta ve borca yapılan iadeler burada yok («İadeler» sekmesinde).",
                    "Bu yerda faqat naqd. To'liq naqd qaytarilgan chek sotuvlarda ham, qaytarishlarda ham ko'rinadi — «Qutida bo'lishi kerak» o'zgarmaydi. Kartaga va qarzga hisoblangan qaytarishlar bu yerda yo'q («Qaytarishlar» bo'limida)."));
            AppendNotOnServerRow(shift, drawerExpected);
            AppendLostRecountRow(shift);
            if (shift.ClosingCash is { } drawerActual)
            {
                var drawerDiff = drawerActual - drawerExpected;
                _drawerDiff = drawerDiff;
                DrawerActualText.Text = $"{drawerActual:N2} {Som}";
                DrawerDiffText.Text = $"{(drawerDiff > 0m ? "+" : "")}{drawerDiff:N2} {Som}";
            }
            else
            {
                DrawerActualText.Text = Tr.T("не пересчитано", "саналган жок", "not counted", "sayılmadı", "sanalmagan");
                DrawerDiffText.Text = "—";
            }
            DrawerCheckPanel.IsVisible = true;
        }
        else
            DrawerCheckPanel.IsVisible = false;

        if (shift.IsActive)
        {
            StatusBadge.Background = ThemeBrush("BrushSuccessSoft", Brushes.DarkGreen);
            StatusDot.Fill = ThemeBrush("BrushUiStatusOk", Brushes.Green);
            StatusText.Foreground = ThemeBrush("BrushUiStatusOk", Brushes.Green);
        }
        else
        {
            // 2026-10-21 (пакет 6, хвост пакета 5): закрытая смена — обычное состояние, значок нейтральный (был красный;
            // красный — только долг и недостача).
            StatusBadge.Background = ThemeBrush("BrushPanelSoft", Brushes.LightGray);
            StatusDot.Fill = ThemeBrush("BrushTextMuted", Brushes.Gray);
            StatusText.Foreground = ThemeBrush("BrushTextSoft", Brushes.DimGray);
        }
    }

    /// <summary>2026-11-01 (живая проверка NBS, Д-1): ожидаемая сумма сервера (expected_cash) с поправкой на известные ошибки сервера (ExchangeCashCorrections: возврат долгового
    /// чека, обмен, предоплата безналом, выдача кассы больше записанной сервером) — как «Касса:» в шапке (ShiftCashOperationsStore.NetForShift) и окно закрытия смены. Раньше X-отчёт
    /// показывал «В ящике должно быть 983» при 981 в ящике. Поправка прибавляется один раз: к сумме сервера; запасная формула (без сервера) считает по журналу кассы и поправки не знает.
    /// MainWindow кладёт в ExpectedCash сумму окна закрытия БЕЗ поправки (она вычитается там же), чтобы не посчитать её дважды.</summary>
    private static decimal? ServerExpectedWithFix(ShiftModel shift) => ShiftExpectedCash.WithFix(shift.ExpectedCash, shift.Id); // общий расчёт: Infrastructure/ShiftExpectedCash

    /// <summary>2026-10-27 (аудит кассы, С-7): наличная часть возвратов смены для «в ящике должно быть» без ответа сервера.
    /// Журнал кассы знает, чем вернули (cash=… в примечании); нет записей — возвраты сервера целиком.</summary>
    /// <summary>2026-12-26 (К9): подпись под «В ящике должно быть» — начальная сумма смены и учтённые наличные возвраты (полная раскладка — «Расшифровка по слагаемым»).</summary>
    public static string ExpectedHint(decimal opening, decimal cashReturns)
    {
        var parts = new List<string>();
        if (opening > 0m)
            parts.Add(Tr.T("в т. ч. начальная сумма ", "анын ичинде баштапкы сумма ", "incl. opening amount ", "başlangıç tutarı dahil ", "shu jumladan boshlang'ich summa ") + $"{opening:N2} {Som}");
        if (cashReturns > 0m)
            parts.Add(Tr.T("возвраты наличными −", "накталай кайтаруулар −", "cash returns −", "nakit iadeler −", "naqd qaytarishlar −") + $"{cashReturns:N2} {Som} "
                + Tr.T("учтены", "эсептелди", "included", "dahil", "hisobga olingan"));
        return string.Join(" · ", parts);
    }

    public static decimal ReturnsForExpected(ShiftModel shift, ServerShiftReport? server, (int Count, decimal Sum)? serverReturns)
    {
        var local = ShiftEventsStore.ListForShift(shift.Id, ShiftEventsStore.KindReturn);
        var localCash = local.Sum(e => (decimal)(CloseShiftDialog.ParseNote(e.Note, "cash") ?? e.Amount));
        var serverTotal = server is { ReturnsTotal: > 0m } fromServer ? fromServer.ReturnsTotal : serverReturns?.Sum;
        if (serverTotal is not { } total || total <= 0m)
            return localCash;
        if (local.Count == 0)
            return total;
        // Возврат без связи (offline=1) мог ещё не дойти до сервера — тогда, как раньше, только журнал кассы (code-review 27.11).
        if (local.Any(e => CloseShiftDialog.ParseNote(e.Note, "offline") is > 0))
            return localCash;
        // 2026-11-27 (живой проход, B): раньше при ЛЮБОЙ записи в журнале кассы бралась только она — возвраты смены, сделанные раньше (другой кассой, у владельца,
        // до переустановки), пропадали, и раскладка «в ящике должно быть» менялась после возврата на кассе (было «продажи 1 573,88 / возвраты −759,90», стало
        // «1 126,98 / −50»). Теперь — возвраты сервера целиком минус то, что по журналу кассы ушло не наличными (карта, счёт долга) и что сервер записал сверх
        // выданного (server_over), но не меньше наличных возвратов журнала.
        // Не наличными = сумма записи − наличная часть (карта, счёт долга, товар при обмене) + записанное сервером сверх выданного.
        var localNotCash = local.Sum(e => (decimal)(e.Amount - (CloseShiftDialog.ParseNote(e.Note, "cash") ?? e.Amount)
                                                    + (CloseShiftDialog.ParseNote(e.Note, "server_over") ?? 0)));
        var cashFromServer = total - Math.Max(0m, localNotCash);
        return Math.Max(localCash, cashFromServer);
    }

    /// <summary>2026-10-27 (С-7): запасная ожидаемая сумма в ящике — общая формула ShiftDrawerMath с оплатами долгов наличными из
    /// отчёта сервера или журнала кассы.</summary>
    private static decimal FallbackExpected(ShiftModel shift, ServerShiftReport? server, decimal opening, decimal deposits, decimal withdrawals, decimal cashReturns)
    {
        var debtPaid = server?.DebtPaymentsCash
                       ?? (decimal)ShiftEventsStore.TotalsForShift(shift.Id).GetValueOrDefault(ShiftEventsStore.KindDebtPayment);
        return ShiftDrawerMath.Expected(opening, shift.CashSales ?? 0m, debtPaid, deposits, withdrawals, cashReturns);
    }

    /// <summary>2026-10-27 (аудит кассы, С-9): «Касса: N» в шапке и окно закрытия считают и то, что ещё не дошло до сервера
    /// (внесения/изъятия без связи, чеки офлайн-очереди), а X-отчёт — по ответу сервера и расходился с шапкой без объяснений.
    /// Строка под раскладкой: сколько «ещё не на сервере» и сколько будет в ящике с этим.</summary>
    private void AppendNotOnServerRow(ShiftModel shift, decimal expected)
    {
        if (!shift.IsActive || !IsServerShift(shift.Id) || _localMode) // 2026-12-05: отчёт по данным кассы это уже включает
            return;
        var notOnServer = CashNotOnServer(shift);
        if (notOnServer == 0m)
            return;
        var sign = notOnServer > 0m ? "+" : "−";
        var note = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Text = Tr.T($"Ещё не на сервере: {sign}{Math.Abs(notOnServer):N2} {Som} (внесения/изъятия, возвраты и оплаты долгов без связи, чеки в очереди и не принятые сервером). С ними в ящике: {expected + notOnServer:N2} {Som} — столько показывает «Касса» в шапке.",
                $"Серверде дагы жок: {sign}{Math.Abs(notOnServer):N2} {Som} (байланышсыз киргизүү/алуулар, кайтаруулар жана карыз төлөөлөр, кезектеги жана сервер кабыл албаган чектер). Алар менен кассада: {expected + notOnServer:N2} {Som} — башкы тилкедеги «Касса» ушуну көрсөтөт.",
                $"Not on the server yet: {sign}{Math.Abs(notOnServer):N2} {Som} (offline deposits/withdrawals, returns and debt payments, queued and server-rejected receipts). With them the drawer should hold {expected + notOnServer:N2} {Som} — this is what “Cash” in the header shows.",
                $"Henüz sunucuda değil: {sign}{Math.Abs(notOnServer):N2} {Som} (bağlantısız para giriş/çıkışları, iadeler ve borç ödemeleri, kuyruktaki ve sunucunun kabul etmediği fişler). Bunlarla çekmecede {expected + notOnServer:N2} {Som} olmalı — üstteki «Kasa» bunu gösterir.",
                $"Hali serverda yo'q: {sign}{Math.Abs(notOnServer):N2} {Som} (aloqasiz kiritish/olishlar, qaytarishlar va qarz to'lovlari, navbatdagi va server qabul qilmagan cheklar). Ular bilan qutida {expected + notOnServer:N2} {Som} bo'lishi kerak — tepadagi «Kassa» shuni ko'rsatadi.")
        };
        note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushTextSoft"));
        DrawerBreakdown.Children.Add(note);
        DrawerNotOnServerText.Text = note.Text; // 2026-12-05: раскладка теперь на вкладке «Деньги», а это предупреждение — и на «Обзоре»
        DrawerNotOnServerText.IsVisible = true;
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 4): сервер закрыл смену сам, а пересчёт кассира (закрытие без связи) на сервер не попал — строка под раскладкой и на «Обзоре».</summary>
    private void AppendLostRecountRow(ShiftModel shift)
    {
        if (ShiftEventsStore.ClosingRecountLostText(shift.Id) is not { } text)
            return;
        var note = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Text = text };
        note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushDanger"));
        DrawerBreakdown.Children.Add(note);
        DrawerNotOnServerText.Text = DrawerNotOnServerText.IsVisible && !string.IsNullOrEmpty(DrawerNotOnServerText.Text) ? DrawerNotOnServerText.Text + "\n" + text : text;
        DrawerNotOnServerText.IsVisible = true;
    }

    /// <summary>Наличные, которых ещё нет в ожидаемой сумме сервера: внесения/изъятия без связи и чеки офлайн-очереди, а с 2026-12-05 — и возвраты (−) и оплаты долгов (+)
    /// без связи (как «Касса:» в шапке). Последние — только когда ожидаемая сумма взята с сервера: запасная формула уже считает их по журналу кассы.</summary>
    private static decimal CashNotOnServer(ShiftModel shift)
    {
        var (pendingDeposits, pendingWithdrawals) = ShiftCashOperationsStore.PendingSumsForShift(shift.Id);
        var sum = ShiftDrawerMath.NotOnServer(pendingDeposits, pendingWithdrawals, OfflineQueueCash.Snapshot(shift.Id).Cash.Values.Sum());
        return ServerExpectedWithFix(shift) is null ? sum : sum + OfflineOperationsStore.PendingCashDelta(shift.Id);
    }

    /// <summary>Возвраты, списания, расход, оплата долгов и скидки за смену.
    ///
    /// Всё это касса считает у себя: в итогах смены на сервере (api/construction/shifts/) таких
    /// полей нет — там только выручка, наличные/безналичные и расход. Прочерк вместо нуля
    /// означает «операций такого рода не было», а у смен, закрытых до появления этого учёта,
    /// он будет стоять всегда — цифры копятся с версии 1.16.86.</summary>
    private void BindExtraTotals(string? shiftId, decimal? serverExpense)
    {
        static string Money(double value) => $"{value:N2} {Som}";

        // Тариф: на «Старт» расширенные итоги — платная доп. услуга. Ряд плиток прячем целиком,
        // а не показываем прочерками: прочерк означает «операций не было», и спутать эти два
        // случая нельзя.
        ExtraTotalsRow.IsVisible = TariffGate.CanUseShiftAnalytics;
        if (!ExtraTotalsRow.IsVisible)
            return;

        var events = ShiftEventsStore.TotalsForShift(shiftId);
        double Get(string kind) => events.TryGetValue(kind, out var value) ? value : 0;

        // 2026-11-13 (проверка денег, п. 7): сторно возврата прошлой смены — отдельная строка под плиткой, в «Возвраты» смены оно не входит (раньше уводило сумму в минус)
        var returnTotals = ShiftEventsStore.ReturnTotalsForShift(shiftId);
        var returns = ShiftReturnsSum(returnTotals.Amount);
        var writeOffs = Get(ShiftEventsStore.KindWriteOff);
        // Расход — с сервера, если он его прислал: касса видит только свои операции, и
        // экран расходился бы с печатным чеком, где эта цифра уже серверная.
        var expenses = serverExpense is { } fromServer ? (double)fromServer : Get(ShiftEventsStore.KindExpense);
        // 2026-10-04, стресс-тест (К5): expense_total сервера — это в том числе изъятия из ящика, а они уже
        // показаны своей строкой «Изъятия» (смена 7e33b63b: расход 40 = изъятие 40 — одни и те же 40 сом
        // дважды). В плитке «Расход» — только то, что сверх изъятий.
        if (serverExpense is not null)
        {
            var shownWithdrawals = _report is { } withWithdrawals
                ? withWithdrawals.Withdrawals
                : ShiftCashOperationsStore.SumsForShift(shiftId).Withdrawals;
            expenses = Math.Max(0, expenses - (double)shownWithdrawals);
        }
        // 2026-10-23 (аудит, круг 8, В-7/М-32): изъятие по статье расхода («Хоз. нужды 1») вычиталось выше как «уже показанное
        // строкой Изъятия», и плитка «Расход» оставалась «—». Если расхода сверх изъятий нет, а изъятия по статьям расхода
        // (без инкассации и без «без статьи») есть — показываем их сумму.
        if (expenses <= 0.005)
        {
            var noCategory = Tr.T("без статьи", "беренесиз", "no category", "kalemsiz", "moddasiz");
            var byArticle = ShiftCashOperationsStore.ArticleSumsForShift(shiftId, withdrawal: true)
                .Where(a => !a.IsCollection && a.Title != noCategory)
                .Sum(a => (double)a.Amount);
            if (byArticle > 0.005)
                expenses = byArticle;
            // 2026-11-27 (живой проход 27.11): журнал статей есть только у кассы, где сделали изъятие — у владельца и на другой кассе плитка была «—» при изъятии
            // «Хоз. нужды 30». Тогда — те же изъятия по статьям расхода из движений смены на сервере (LoadServerExpenseArticlesAsync); сервер не ответил — как раньше.
            else if (_serverExpenseArticles is > 0.005 and var fromFlows)
                expenses = fromFlows;
        }
        var debtPaid = Get(ShiftEventsStore.KindDebtPayment);
        // 2026-10-04, стресс-тест: оплата долгов смены есть и в отчёте сервера (debt_payments_cash) —
        // в программе владельца и на другой кассе локального журнала нет, плитка показывала «—»
        // при оплате 30 сом в смене. Берём большее. 2026-10-18, второй круг ревью: и журнал кассы здесь — только наличные
        // (безнал — свой вид события, подписью ниже), так что обе цифры — наличные в ящике.
        if (_report is { DebtPaymentsCash: > 0m } withDebtPayments)
            debtPaid = Math.Max(debtPaid, (double)withDebtPayments.DebtPaymentsCash!.Value);

        // 2026-11-06: В6 Д4-18 — возврат уменьшает выручку, поэтому со знаком «−» (обычным цветом: красный — только долг и недостача).
        ReturnsText.Text = returns > 0.005 ? "−" + Money(returns) : returns < -0.005 ? "+" + Money(-returns) : "—"; // 2026-11-13: сторно сверх возвратов смены не прячем
        // 2026-10-22 (аудит 1.17.59, П-Д): сервер списывает при возврате больше, чем касса выдала (скидка на чек, ТЗ 19.9) —
        // та же строка-пояснение, что в окне закрытия смены (CloseShiftDialog, server_over в записи возврата).
        var serverOver = ShiftEventsStore.ListForShift(shiftId, ShiftEventsStore.KindReturn)
            .Sum(r => CloseShiftDialog.ParseNote(r.Note, "server_over") ?? 0);
        // 2026-11-13 (п. 7): под плиткой — и «Отмена возврата прошлой смены» (наличные вернулись в ящик / выданы), если она была
        var prevLine = "";
        if (Math.Abs(returnTotals.PrevAmount) > 0.005m)
            prevLine = returnTotals.PrevAmount < 0m
                ? Tr.T($"Отмена возврата прошлой смены: +{Money((double)-returnTotals.PrevAmount)} (наличными в ящик {Money((double)Math.Max(0m, -returnTotals.PrevCash))})",
                    $"Өткөн сменанын кайтарууну жокко чыгаруу: +{Money((double)-returnTotals.PrevAmount)} (накталай кутуга {Money((double)Math.Max(0m, -returnTotals.PrevCash))})",
                    $"Reversal of a previous shift's return: +{Money((double)-returnTotals.PrevAmount)} (cash to the drawer {Money((double)Math.Max(0m, -returnTotals.PrevCash))})",
                    $"Önceki vardiya iadesinin iptali: +{Money((double)-returnTotals.PrevAmount)} (nakit çekmeceye {Money((double)Math.Max(0m, -returnTotals.PrevCash))})",
                    $"O'tgan smena qaytarishini bekor qilish: +{Money((double)-returnTotals.PrevAmount)} (naqd tortmaga {Money((double)Math.Max(0m, -returnTotals.PrevCash))})")
                : Tr.T($"Доплата по возврату прошлой смены: −{Money((double)returnTotals.PrevAmount)}", $"Өткөн сменанын кайтаруусу боюнча кошумча төлөм: −{Money((double)returnTotals.PrevAmount)}",
                    $"Extra payout on a previous shift's return: −{Money((double)returnTotals.PrevAmount)}", $"Önceki vardiya iadesi için ek ödeme: −{Money((double)returnTotals.PrevAmount)}",
                    $"O'tgan smena qaytarishi bo'yicha qo'shimcha to'lov: −{Money((double)returnTotals.PrevAmount)}");
        ReturnsOverText.IsVisible = serverOver > 0.005 || prevLine.Length > 0;
        ReturnsOverText.Text = (serverOver > 0.005
            ? Tr.T($"Сервер записал возвраты больше выданного — {Money(serverOver)}",
                $"Сервер кайтарууларды берилгенден көп жазды — {Money(serverOver)}",
                $"The server recorded returns above what was paid out — {Money(serverOver)}",
                $"Sunucu iadeleri verilenden fazla kaydetti — {Money(serverOver)}",
                $"Server qaytarishlarni berilganidan ko'p yozdi — {Money(serverOver)}")
            : "") + (serverOver > 0.005 && prevLine.Length > 0 ? "\n" : "") + prevLine;
        // 2026-11-14 (ответ Умара 13.11 вечер, П0-3): возвраты, ушедшие в уменьшение долга клиента, — отдельной строкой; в «в ящике должно быть» не входят (деньги не выдавались).
        if (_report is { ReturnsDebtOffset: > 0m } debtOffset)
        {
            var debtOffsetLine = DebtOffsetText(debtOffset.ReturnsDebtOffset!.Value, debtOffset.ReturnsDebtOffsetCount, Money((double)debtOffset.ReturnsDebtOffset!.Value));
            ReturnsOverText.Text = string.IsNullOrEmpty(ReturnsOverText.Text) ? debtOffsetLine : ReturnsOverText.Text + "\n" + debtOffsetLine;
            ReturnsOverText.IsVisible = true;
        }
        // 2026-11-28 (ответ Умара 28.11): возвраты по чекам других смен (returns_other_shift_cash_out/_back) — строкой под плиткой «Возвраты»; нет ключей или ноль — ничего.
        if (ReturnsOtherShiftReport.SummaryLine(_report) is { } otherShiftLine)
        {
            ReturnsOverText.Text = string.IsNullOrEmpty(ReturnsOverText.Text) ? otherShiftLine : ReturnsOverText.Text + "\n" + otherShiftLine;
            ReturnsOverText.IsVisible = true;
        }
        WriteOffsText.Text = writeOffs > 0.005 ? Money(writeOffs) : "—";
        ExpenseText.Text = expenses > 0.005 ? Money(expenses) : "—";
        DebtPaidText.Text = debtPaid > 0.005 ? Money(debtPaid) : "—";
        // 2026-10-18, ревью: плитка выше — наличные (локальный журнал или debt_payments_cash сервера); безнал — отдельно.
        // 2026-11-28 (ответ Умара): безнал по долгам — из debt_payments_noncash отчёта сервера, если ключ есть (большее из сервера и журнала этой кассы); нет ключа — журнал, как раньше.
        var debtPaidNonCash = _report is { } nonCashReport
            ? (double)nonCashReport.DebtPaidNonCash((decimal)Get(ShiftEventsStore.KindDebtPaymentNonCash))
            : Get(ShiftEventsStore.KindDebtPaymentNonCash);
        DebtPaidNonCashText.IsVisible = debtPaidNonCash > 0.005;
        DebtPaidNonCashText.Text = Tr.T("+ безналом: ", "+ накталайсыз: ", "+ non-cash: ", "+ nakitsiz: ", "+ naqdsiz: ") + Money(debtPaidNonCash);

        var adjustments = ClientLoyaltyStore.AdjustmentsForShift(shiftId);
        var discounts = Math.Max(adjustments.Discounts, _serverDiscounts);
        var pointsRedeemed = adjustments.PointsRedeemed;
        // 2026-09-28: скидки смены (на строку и на чек, с любой кассы) и оплата бонусами — из
        // отчёта смены сервера. Бонусы, списанные только в локальной программе лояльности, сервер
        // не видит — их берём у кассы, если сервер своих не прислал.
        if (_report is { } report)
        {
            discounts = (double)report.Discounts;
            if (report.BonusRedeemed > 0m)
                pointsRedeemed = (double)report.BonusRedeemed;
        }
        DiscountsText.Text = discounts > 0.005 ? Money(discounts) : "—";

        // Оплату бонусами показываем отдельной строкой под скидкой: она входит в общую сумму
        // скидок, и без пояснения владелец считал бы её дважды.
        PointsRedeemedText.IsVisible = pointsRedeemed > 0.005;
        PointsRedeemedText.Text = Tr.T($"из них бонусами: {pointsRedeemed:N2}",
            $"анын ичинен бонус менен: {pointsRedeemed:N2}",
            $"of which paid with points: {pointsRedeemed:N2}",
            $"puanla ödenen: {pointsRedeemed:N2}",
            $"shundan bonus bilan: {pointsRedeemed:N2}");
    }

    /// <summary>Сумма плитки «Возвраты» (2026-12-05 — отдельным методом: её же называет вкладка «Возвраты»). 2026-09-28 (BE-09/BE-10): возвраты — с сервера:
    /// из отчёта смены, а пока он их не считает (returns_total = 0, у возвратов нет смены) — по списку возвратов сервера. Локальный журнал — только если сервера нет.</summary>
    private double ShiftReturnsSum(decimal journal)
    {
        if (_report is { ReturnsTotal: > 0m } withReturns)
            return (double)withReturns.ReturnsTotal;
        return _serverShiftReturns is { } serverReturns ? (double)serverReturns.Sum : (double)journal;
    }

    /// <summary>2026-10-22 (аудит 1.17.59, П-Д): плитка «Долг» красная только когда долг есть; «Долг 0,00» — обычная плитка
    /// (красный — для долга, правило 4). null — «—» (долг неизвестен), плитка обычная.</summary>
    private void SetDebtText(decimal? debt)
    {
        DebtText.Text = debt is { } value ? $"{value:N2} {Som}" : "—";
        // 2026-10-23 (аудит К6): «Долг 0,00» рядом с «Продажи в долг: 3,00» читался как противоречие — плитка называется «Остаток долга».
        DebtLabelText.Text = Tr.T("Остаток долга", "Карыздын калдыгы", "Debt balance", "Borç bakiyesi", "Qarz qoldig'i");
        ToolTip.SetTip(DebtTile, Tr.T("Сколько клиенты ещё должны по долговым чекам смены. «Продажи в долг» — сколько выдано в долг за смену; часть могла быть уже оплачена.",
            "Сменанын карызга чектери боюнча кардарлар дагы канча карыз. «Карызга сатуулар» — смена ичинде карызга берилгени; бир бөлүгү төлөнгөн болушу мүмкүн.",
            "How much customers still owe on the shift's credit receipts. “Credit sales” is what was given on credit during the shift; part of it may already be paid.",
            "Müşterilerin vardiyadaki veresiye fişlerinde hâlâ borçlu olduğu tutar. “Veresiye satışlar” vardiyada borca verilen tutardır; bir kısmı ödenmiş olabilir.",
            "Mijozlar smenadagi qarz cheklari bo'yicha hali qancha qarzdor. «Qarzga sotuvlar» — smenada qarzga berilgani; bir qismi to'langan bo'lishi mumkin."));
        var has = debt is > 0.005m;
        DebtTile.Bind(Border.BackgroundProperty, DebtTile.GetResourceObservable(has ? "BrushDangerSoft" : "BrushSurfaceSubtle"));
        DebtTile.Bind(Border.BorderBrushProperty, DebtTile.GetResourceObservable(has ? "BrushDanger" : "BrushBorder"));
        DebtLabelText.Bind(TextBlock.ForegroundProperty, DebtLabelText.GetResourceObservable(has ? "BrushDanger" : "BrushTextSoft"));
        DebtText.Bind(TextBlock.ForegroundProperty, DebtText.GetResourceObservable(has ? "BrushDanger" : "BrushText"));
    }

    /// <summary>Подпись под плиткой «Наличные»/«Безналичные»: сколько из суммы — смешанной оплатой.</summary>
    private static string MixedLine(decimal amount) => Tr.T(
        $"в т. ч. смешанная: {amount:N2}",
        $"анын ичинде аралаш: {amount:N2}",
        $"incl. mixed: {amount:N2}",
        $"karışık dahil: {amount:N2}",
        $"shu jumladan aralash: {amount:N2}");

    /// <summary>2026-10-04, К4: сколько из суммы плитки внесено при продаже в долг (предоплата).</summary>
    private static string PrepaymentLine(decimal amount) => Tr.T(
        $"в т. ч. предоплата долга: {amount:N2}",
        $"анын ичинде карыздын алдын ала төлөмү: {amount:N2}",
        $"incl. debt prepayment: {amount:N2}",
        $"borç ön ödemesi dahil: {amount:N2}",
        $"shu jumladan qarz oldindan to'lovi: {amount:N2}");

    /// <summary>Строки под плиткой: смешанная и предоплата долга — каждая своей строкой, если есть.</summary>
    private static string SubLines(decimal mixed, decimal prepaid)
    {
        var lines = new List<string>(2);
        if (mixed > 0m)
            lines.Add(MixedLine(mixed));
        if (prepaid > 0m)
            lines.Add(PrepaymentLine(prepaid));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>2026-09-28, регресс 1.17.19: в смене была скидка 10 % на строку, а плитка
    /// «Скидки» показывала прочерк — она считала только скидки программы лояльности
    /// (ClientLoyaltyStore), а обычные скидки кассира в неё не попадали. Нажатие на ту же
    /// плитку при этом показывало скидку: детализация берёт discount_total чеков смены.
    /// Теперь плитка — та же сумма, что и в детализации (отменённые/возвращённые чеки не в
    /// счёт). Бонусы сервер тоже видит скидкой по строкам, поэтому берём большее из двух.</summary>
    private async Task ShowServerDiscountsAsync()
    {
        try
        {
            var sales = await SaleRows().ConfigureAwait(true);
            var fromServer = sales
                .Where(s => !string.Equals(s.Status, "canceled", StringComparison.OrdinalIgnoreCase))
                .Sum(s => s.Discount);
            _serverDiscounts = fromServer;
            // Отчёт смены сервера уже показал скидки (2026-09-28) — свой подсчёт по чекам не нужен.
            if (_report is not null)
                return;
            var discounts = Math.Max(fromServer, ClientLoyaltyStore.AdjustmentsForShift(_shift?.Id).Discounts);
            if (ExtraTotalsRow.IsVisible && discounts > 0.005)
                DiscountsText.Text = $"{discounts:N2} {Som}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ошибку загрузки чеков уже записал SaleRows(); плитка остаётся как была.
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>2026-09-15, живой баг ("Долг для уже закрытых смен в Истории смен показывает
    /// не то") — первичное значение shift.DebtSales может быть из непроверенного поля сервера;
    /// вызывающий код (ShiftHistoryViewModel) уточняет его асинхронно тем же надёжным способом,
    /// что уже работает для только что закрытой смены, и подставляет сюда, если диалог ещё открыт.</summary>
    public void RefreshDebtDisplay(decimal debt)
    {
        // 2026-09-28: долг смены уже дал отчёт смены сервера (остаток долга по продажам смены) —
        // его и оставляем, чтобы окно и печать показывали одну и ту же цифру сервера.
        if (_report is not null)
            return;
        // Окно могло заменить свою копию смены свежей с сервера — долг нужен и ей (печать).
        if (_shift is not null)
            _shift.DebtSales = debt;
        SetDebtText(debt);
    }

    /// <summary>2026-09-27: Z-отчёт после закрытия смены ждал расчёта долга (список продаж и
    /// сделка по каждой долговой продаже — от 0,4 до нескольких секунд) и только потом
    /// открывался. Теперь он открывается сразу, в плитке «Долг» — «…», а долг подставляется,
    /// когда посчитается; <paramref name="fallback"/> — если посчитать не удалось (как раньше).
    /// Печать дожидается долга, чтобы бумажный отчёт был тем же, что и раньше.</summary>
    public Task ApplyDebtWhenResolvedAsync(Task<decimal?> pending, decimal? fallback)
    {
        DebtText.Text = "…";
        return _pendingDebt = ApplyAsync();

        async Task ApplyAsync()
        {
            decimal? debt = null;
            try
            {
                debt = await pending.ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Отчёт смены: долг не посчитан: {ex.Message}", "SHIFT");
            }

            debt ??= fallback;
            // Отчёт смены сервера пришёл раньше — долг из него (2026-09-28, см. RefreshDebtDisplay).
            if (_report is { } report)
                debt = report.Debt;
            if (_shift is not null)
                _shift.DebtSales = debt;
            SetDebtText(debt);
        }
    }

    /// <summary>Подпись валюты на экране (на печатном отчёте остаётся «сом»).</summary>
    private static string Som => Tr.T("сом", "сом", "som", "som", "so'm");

    private IBrush ThemeBrush(string key, IBrush fallback) =>
        Application.Current?.TryFindResource(key, ActualThemeVariant, out var value) == true
        && value is IBrush brush
            ? brush
            : fallback;

    private void Tile_PointerReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (_shift is null || sender is not Control { Tag: string kind })
            return;
        // 2026-10-05: как плитки «Финансов» (FinanceWindow.Kpi_PointerPressed) — на телефоне касания во время
        // открытия окна снова попадали в плитку и открывали окно за окном. Окно — после касания, одно.
        e.Handled = true;
        OpenTile(kind);
    }

    /// <summary>2026-10-22 (модалки, пакет 2): плитка в фокусе (Tab) открывается Enter или пробелом — как касанием.</summary>
    private void Tile_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Space) || _shift is null || sender is not Control { Tag: string kind })
            return;
        e.Handled = true;
        OpenTile(kind);
    }

    private void OpenTile(string kind)
    {
        if (_drillDownOpen)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_drillDownOpen || _shift is null)
                return;
            _drillDownOpen = true;
            try
            {
                PosDialogHost.Show(new ShiftDrillDownDialog(_shift, kind, IsServerShift(_shift.Id) && !_localMode ? SaleRows() : null), this); // 2026-10-30: отчёт из данных кассы — чеков смены на сервере нет
            }
            finally
            {
                _drillDownOpen = false;
            }
        });
    }

    private bool _drillDownOpen;

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close(false);
    }

    /// <summary>2026-09-14, по просьбе пользователя ("нужен подробный отчёт при закрытии
    /// смены, как на вебке") — печатает ту же разбивку, что показана на экране, плюс
    /// начальную сумму и расхождение факта с ожидаемым остатком (нужны для сверки кассы, но
    /// на самом диалоге не показываются — там уже есть отдельный расчёт до закрытия, см.
    /// CloseShiftDialog).</summary>
    /// <summary>2026-11-14: строка «Возвраты в счёт долга: 300,00 сом (2) — в ящик не входят» (экран X/Z и печать).</summary>
    internal static string DebtOffsetText(decimal amount, int? count, string money)
    {
        var n = count is > 0 ? $" ({count})" : "";
        return Tr.T($"Возвраты в счёт долга: {money}{n} — в ящик не входят",
            $"Карызга эсептелген кайтаруулар: {money}{n} — кутуга кирбейт",
            $"Returns offset against debt: {money}{n} — not in the drawer",
            $"Borca mahsup edilen iadeler: {money}{n} — çekmeceye girmez",
            $"Qarzga hisoblangan qaytarishlar: {money}{n} — tortmaga kirmaydi");
    }

    private async void Print_Click(object? sender, RoutedEventArgs e)
    {
        if (_shift is null || PrintButton is null)
            return;

        PrintButton.IsEnabled = false;
        try
        {
            // Долг закрытой смены ещё считается — печатаем, когда он придёт (см. ApplyDebtWhenResolvedAsync).
            // 2026-11-03 (С-11): «Печать» ждёт загрузки не дольше 3 с и печатает то, что на экране (раньше без срока — кнопка серая до ~110 с).
            if (_pendingDebt is { IsCompleted: false } pendingDebt)
                await Task.WhenAny(pendingDebt, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(true);
            // Отчёт смены сервера ещё грузится — печатаем с его цифрами, как на экране (2026-09-28).
            if (_reportTask is { IsCompleted: false } pendingReport)
                await Task.WhenAny(pendingReport, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(true);

            var returns = _report is { ReturnsTotal: > 0m } r
                ? (r.ReturnsCount, r.ReturnsTotal)
                : _serverShiftReturns;
            var rentals = _rentalsTask is { IsCompleted: true } rentalsTask ? await rentalsTask.ConfigureAwait(true) : null; // 2026-11-03 (С-11): незагруженный прокат не ждём
            var report = BuildPrintableReport(_shift, _report, returns, rentals, _localMode);
            // 2026-11-03 (ревью С-4): что-то из данных сервера не успело загрузиться за 3 с — печатаем по данным кассы и ЧЕСТНО пишем об этом на бумаге
            // (иначе отчёт без долгов смены/проката/ожидаемой суммы сервера уйдёт в кассовую папку как полный).
            var missing = new List<string>();
            if (!_provisional && _reportTask is { } rt0 && (!rt0.IsCompleted || _report is null)) // 2026-11-27 (A): у предварительного отчёта своя пометка ниже
                missing.Add(Tr.T("отчёт и ожидаемая сумма сервера", "сервердин отчёту жана күтүлгөн сумма", "server report and expected amount", "sunucu raporu ve beklenen tutar", "server hisoboti va kutilgan summa"));
            if (_pendingDebt is { IsCompleted: false })
                missing.Add(Tr.T("долги смены", "сменанын карыздары", "shift debts", "vardiya borçları", "smena qarzlari"));
            if (_rentalsTask is { IsCompleted: false })
                missing.Add(Tr.T("прокат", "ижара", "rental", "kiralama", "ijara"));
            if (missing.Count > 0)
            {
                report += Environment.NewLine + "------------------------------" + Environment.NewLine
                    + Tr.T("! Данные кассы: сервер не ответил, без: ", "! Касса маалыматтары: сервер жооп берген жок, жок: ", "! Till data only: server did not answer, missing: ", "! Yalnızca kasa verisi: sunucu yanıt vermedi, eksik: ", "! Faqat kassa ma'lumoti: server javob bermadi, yo'q: ")
                    + string.Join(", ", missing) + Environment.NewLine;
                PosLogger.Log($"Печать X/Z: сервер не успел ответить за 3 с — на бумаге пометка «без: {string.Join(", ", missing)}».", "SHIFT");
            }
            // 2026-11-27 (A): отчёт закрытой смены сервер ещё не отдал — на бумаге честная пометка; после обновления окна «Печать» печатает серверные цифры.
            if (_provisional)
                report += Environment.NewLine + Tr.T("! Предварительно: данные уточняются после синхронизации с сервером", "! Алдын ала: маалыматтар сервер менен синхрондоштуруудан кийин такталат",
                    "! Preliminary: figures are refined after syncing with the server", "! Ön bilgi: veriler sunucuyla senkronizasyondan sonra netleşir",
                    "! Dastlabki: ma'lumotlar server bilan sinxronlashdan keyin aniqlanadi") + Environment.NewLine;
            var ok = await App.GetRequiredService<ICashShiftService>().PrintReportAsync(report).ConfigureAwait(true);
            if (!ok)
                PosMessageBox.Show(this,
                    Tr.T("Не удалось напечатать отчёт — проверьте подключение принтера.",
                        "Отчётту басып чыгаруу мүмкүн болгон жок — принтердин туташканын текшериңиз.",
                        "Could not print the report — check the printer connection.",
                        "Rapor yazdırılamadı — yazıcı bağlantısını kontrol edin.",
                        "Hisobotni chop etib bo'lmadi — printer ulanishini tekshiring."),
                    Tr.T("Печать", "Басып чыгаруу", "Print", "Yazdır", "Chop etish"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            PrintButton.IsEnabled = true;
        }
    }

    /// <param name="server">2026-09-28: отчёт смены сервера (BE-10); с ним печатаются смешанная
    /// оплата раздельно, скидки, возвраты, внесения/изъятия и ожидаемый остаток сервера. null —
    /// как раньше, по итогам смены и журналу этой кассы.</param>
    /// <param name="returns">Возвраты смены с сервера (число, сумма); null — не известны.</param>
    private static string BuildPrintableReport(ShiftModel shift, ServerShiftReport? server = null, (int Count, decimal Sum)? returns = null,
        RentalShiftSummary? rentals = null, bool localReport = false)
    {
        // 2026-10-27 (аудит кассы, С-8, Н-19): раньше и X, и Z печатались одним заголовком «ОТЧЁТ ПО СМЕНЕ» и только по-русски;
        // X (смена открыта) вообще не печатал «в ящике должно быть». Теперь заголовок — X или Z, подписи на 5 языках (Tr.T),
        // ожидаемая сумма в ящике печатается всегда, фактическая и расхождение — когда смена закрыта (пересчёт сделан).
        var closed = shift.ClosedAt is not null
                     || (shift.Status ?? "").Contains("Закрыт", StringComparison.OrdinalIgnoreCase)
                     || (shift.Status ?? "").Contains("closed", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine(closed
            ? Tr.T("*** Z-ОТЧЁТ (смена закрыта) ***", "*** Z-ОТЧЁТ (смена жабылды) ***", "*** Z-REPORT (shift closed) ***", "*** Z RAPORU (vardiya kapandı) ***", "*** Z-HISOBOT (smena yopildi) ***")
            : Tr.T("*** X-ОТЧЁТ (смена открыта) ***", "*** X-ОТЧЁТ (смена ачык) ***", "*** X-REPORT (shift open) ***", "*** X RAPORU (vardiya açık) ***", "*** X-HISOBOT (smena ochiq) ***"));
        sb.AppendLine(ReadableNames.Shift(shift.OpenedAt)); // 2026-12-05: вместо обрезка служебного номера смены
        sb.AppendLine($"{Tr.T("Кассир", "Кассир", "Cashier", "Kasiyer", "Kassir")}: {(string.IsNullOrWhiteSpace(shift.Cashier) ? "—" : shift.Cashier)}");
        sb.AppendLine($"{Tr.T("Открыта", "Ачылган", "Opened", "Açılış", "Ochilgan")}: {shift.OpenedAt?.ToString("dd.MM.yyyy HH:mm") ?? "—"}");
        sb.AppendLine($"{Tr.T("Закрыта", "Жабылган", "Closed", "Kapanış", "Yopilgan")}: {shift.ClosedAt?.ToString("dd.MM.yyyy HH:mm") ?? "—"}");
        sb.AppendLine("------------------------------");
        sb.AppendLine($"{Tr.T("Чеков", "Чектер", "Receipts", "Fiş sayısı", "Cheklar")}: {shift.SalesCount?.ToString(CultureInfo.InvariantCulture) ?? "—"}");
        // 2026-10-23 (аудит К5, п. 3): выручка без долга + продажи в долг отдельной строкой.
        // 2026-11-28 (фото Z-отчёта клиента: безнал не напечатан, «в т.ч. смешанная» дважды с разными суммами): блок оплат — общий построитель
        // ShiftPaymentReportLines (безнал с разбивкой по способам, смешанная — «(нал.)» и «(безнал)», «нет данных» вместо пропуска).
        foreach (var paymentLine in ShiftPaymentReportLines.Build(shift, server))
            sb.AppendLine(paymentLine);
        // Скидки и возвраты — строками отчёта сервера (2026-09-28); без него их печатал только
        // X/Z-отчёт по счётчикам кассы.
        if (server is { Discounts: > 0m })
        {
            sb.AppendLine($"{Tr.T("Скидки", "Арзандатуулар", "Discounts", "İndirimler", "Chegirmalar")}: {server.Discounts.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            if (server.BonusRedeemed > 0m)
                sb.AppendLine($"  {Tr.T("из них бонусами", "анын ичинде бонус менен", "of which points", "puanla ödenen", "shundan bonus bilan")}: {server.BonusRedeemed.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
        }
        if (returns is { Sum: > 0m } ret)
        {
            sb.AppendLine($"{Tr.T("Возвраты", "Кайтаруулар", "Returns", "İadeler", "Qaytarishlar")}: {ret.Count} / {ret.Sum.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            // 2026-11-28 (безнал в отчётах): возвраты наличными (вычтены из «в ящике должно быть») и не из ящика (карта, счёт долга) — своими строками,
            // та же наличная часть, что берёт расчёт ящика ниже (ReturnsForExpected).
            var cashReturnsPrint = Math.Min(ret.Sum, ReturnsForExpected(shift, server, returns));
            if (ret.Sum - cashReturnsPrint > 0.005m)
            {
                sb.AppendLine($"  {Tr.T("возвраты наличными", "накталай кайтаруулар", "cash returns", "nakit iadeler", "naqd qaytarishlar")}: {cashReturnsPrint.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
                sb.AppendLine($"  {Tr.T("возвраты не из ящика", "кутудан эмес кайтаруулар", "returns not from drawer", "çekmece dışı iadeler", "qutidan emas qaytarishlar")}: {(ret.Sum - cashReturnsPrint).ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            }
        }
        // 2026-11-14 (ответ Умара 13.11 вечер, П0-3): возвраты в счёт долга — отдельной строкой (в ящик не входят).
        if (server is { ReturnsDebtOffset: > 0m } debtOffsetPrint)
            sb.AppendLine(DebtOffsetText(debtOffsetPrint.ReturnsDebtOffset!.Value, debtOffsetPrint.ReturnsDebtOffsetCount, debtOffsetPrint.ReturnsDebtOffset!.Value.ToString("0.00", CultureInfo.InvariantCulture) + " " + Som));
        // 2026-11-28 (ответ Умара 28.11): возвраты по чекам других смен — выдано из ящика / вернулось в смену (есть в «в ящике должно быть» сервера); нет ключей или ноль — строк нет.
        foreach (var otherShiftLine in ReturnsOtherShiftReport.PrintLines(server))
            sb.AppendLine(otherShiftLine);
        sb.AppendLine("------------------------------");

        // Внесения и изъятия из денежного ящика. Раньше отчёт их не знал вовсе: «ожидаемый
        // остаток» считался как начальная сумма плюс наличная выручка, поэтому изъятие 40 000
        // в середине смены печаталось как расхождение на те же 40 000 — и противоречило окну
        // закрытия смены, которое эти операции учитывает (см. MainWindow.CloseShiftAsync).
        // Приходы и расходы берём у сервера: он знает обо всех операциях, включая сделанные
        // на вебе и на других кассах. Локальный cash_history.json — только запасной вариант на
        // случай, когда сервер этих полей не прислал (старая версия API или работа офлайн).
        var (localDeposits, localWithdrawals) = ShiftCashOperationsStore.SumsForShift(shift.Id);
        var deposits = shift.IncomeTotal ?? localDeposits;
        var withdrawals = shift.ExpenseTotal ?? localWithdrawals;
        // 2026-09-28: с отчётом смены сервера внесения и изъятия — его отдельные поля deposits/
        // withdrawals (income_total туда же включает, например, наличную оплату долгов — она
        // печатается своей строкой «Прочие приходы»).
        var otherIncome = 0m;
        // 2026-10-01, ТЗ-BE-2026-04 AN-02 (сделано на сервере): наличные, внесённые при продаже в долг,
        // и оплата долгов наличными — отдельными строками; обе входят в ожидаемую наличность сервера.
        var debtPrepaidCash = server?.DebtPrepaymentsCash ?? 0m;
        var debtPaidCash = server?.DebtPaymentsCash ?? 0m;
        // 2026-11-26 (владелец: «при оплате долга — наличными или безналичными»): оплата долгов безналом — отдельной строкой Z/X-отчёта, в «в ящике должно быть»
        // не входит. Сервер в отчёте смены безнал по долгам не присылает — берём журнал этой кассы (способ — видом события debt_payment_noncash).
        var debtPaidNonCash = (decimal)ShiftEventsStore.TotalsForShift(shift.Id).GetValueOrDefault(ShiftEventsStore.KindDebtPaymentNonCash);
        if (server is not null)
            debtPaidNonCash = server.DebtPaidNonCash(debtPaidNonCash); // 2026-11-28 (ответ Умара): debt_payments_noncash сервера, если ключ есть; нет — журнал, как раньше
        if (server is null)
            debtPaidCash = (decimal)ShiftEventsStore.TotalsForShift(shift.Id).GetValueOrDefault(ShiftEventsStore.KindDebtPayment); // 2026-11-26: без отчёта сервера — наличные из журнала кассы (как «в ящике должно быть» ниже)
        if (server is not null)
        {
            deposits = server.Deposits;
            withdrawals = server.Withdrawals;
            // 2026-10-04, стресс-тест: income_total сервера включает и наличные, внесённые при продаже в
            // долг (смена 7e33b63b: 150 = внесение 100 + оплата долгов 30 + предоплата 20). Без вычета
            // предоплаты она печаталась дважды — своей строкой и ещё раз в «Прочих приходах».
            otherIncome = Math.Max(0m, server.IncomeTotal - server.Deposits - debtPaidCash - debtPrepaidCash);
        }
        // 2026-10-04 (К4): предоплата долга наличными уже в «наличных» выше (строкой «в т.ч.») — здесь её
        // больше не печатаем, иначе читатель сложил бы её второй раз. Из «Прочих приходов» она по-прежнему
        // вычитается.
        if (deposits > 0m || withdrawals > 0m || otherIncome > 0m || debtPaidCash > 0m || debtPaidNonCash > 0m)
        {
            if (deposits > 0m)
                sb.AppendLine($"{Tr.T("Внесения", "Киргизүүлөр", "Deposits", "Para girişleri", "Kiritishlar")}: +{deposits.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            if (debtPaidCash > 0m)
                sb.AppendLine($"{Tr.T("Оплата долгов наличными", "Карыздарды накталай төлөө", "Debt payments in cash", "Nakit borç ödemeleri", "Qarz to'lovlari naqd")}: +{debtPaidCash.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            if (debtPaidNonCash > 0m)
            {
                sb.AppendLine($"{Tr.T("Оплата долгов безналом", "Карыздарды накталайсыз төлөө", "Debt payments non-cash", "Nakitsiz borç ödemeleri", "Qarz to'lovlari naqdsiz")}: +{debtPaidNonCash.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
                sb.AppendLine($"  ({Tr.T("в ящик не входит", "кутуга кирбейт", "not in the drawer", "çekmeceye girmez", "tortmaga kirmaydi")})");
            }
            if (otherIncome > 0m)
                // Погашения долгов сервер сам пишет в смену (debt_repayment) — они здесь, одной строкой
                // сервера; локальный счётчик «Оплата долгов» к ней не прибавляется.
                sb.AppendLine($"{Tr.T("Прочие приходы (оплата долгов и др.)", "Башка түшүүлөр (карыз төлөө ж.б.)", "Other income (debt payments etc.)", "Diğer gelirler (borç ödemeleri vb.)", "Boshqa tushumlar (qarz to'lovlari va b.)")}: +{otherIncome.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            if (withdrawals > 0m)
                sb.AppendLine($"{Tr.T("Изъятия (расход)", "Алуулар (чыгым)", "Withdrawals (expense)", "Para çıkışları (gider)", "Olishlar (xarajat)")}: -{withdrawals.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            sb.AppendLine("------------------------------");
        }

        if (shift.OpeningCash is { } opening)
        {
            sb.AppendLine($"{Tr.T("Начальная сумма", "Баштапкы сумма", "Opening amount", "Başlangıç tutarı", "Boshlang'ich summa")}: {opening.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            // Ожидаемый остаток тоже с сервера (или из окна закрытия — MainWindow кладёт его в ExpectedCash), если он есть: свой расчёт
            // повторял бы серверный и расходился с ним ровно на те операции, о которых касса не знает.
            // 2026-10-27 (С-7): запасная формула — общая (ShiftDrawerMath): начало + наличные + оплаты долгов + внесения − изъятия − наличные возвраты.
            // Раньше она не знала внесений, оплат долгов и возвратов, и Z без ответа сервера расходился с окном закрытия.
            var fallbackDeposits = server?.Deposits ?? localDeposits;
            var expected = ServerExpectedWithFix(shift)
                ?? FallbackExpected(shift, server, opening, fallbackDeposits, withdrawals, ReturnsForExpected(shift, server, returns));
            sb.AppendLine($"{Tr.T("В ящике должно быть", "Кассада болушу керек", "Should be in the drawer", "Çekmecede olması gereken", "Qutida bo'lishi kerak")}: {expected.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            if (shift.ClosingCash is { } actual)
            {
                var diff = actual - expected;
                sb.AppendLine($"{Tr.T("Фактический остаток", "Чыныгы калдык", "Actual balance", "Fiili bakiye", "Haqiqiy qoldiq")}: {actual.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
                sb.AppendLine($"{Tr.T("Расхождение", "Айырма", "Difference", "Fark", "Farq")}: {diff.ToString("+0.00;-0.00", CultureInfo.InvariantCulture)} {Som}");
            }
            else if (!closed && !localReport && IsServerShift(shift.Id))
            {
                // 2026-10-27 (С-9): X-отчёт — по ответу сервера; «Касса» в шапке считает ещё и то, что до сервера не дошло.
                var notOnServer = CashNotOnServer(shift);
                if (notOnServer != 0m)
                    sb.AppendLine($"{Tr.T("Ещё не на сервере", "Серверде дагы жок", "Not on the server yet", "Henüz sunucuda değil", "Hali serverda yo'q")}: {notOnServer.ToString("+0.00;-0.00", CultureInfo.InvariantCulture)} {Som}; "
                                  + $"{Tr.T("с ними в ящике", "алар менен кассада", "with them in the drawer", "bunlarla çekmecede", "ular bilan qutida")}: {(expected + notOnServer).ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
            }
        }
        else if (shift.ClosingCash is { } actualOnly)
        {
            sb.AppendLine($"{Tr.T("Фактический остаток", "Чыныгы калдык", "Actual balance", "Fiili bakiye", "Haqiqiy qoldiq")}: {actualOnly.ToString("0.00", CultureInfo.InvariantCulture)} {Som}");
        }
        // 2026-10-04, клиент: прокат в Z-отчёте.
        if (rentals is { IsEmpty: false })
        {
            sb.AppendLine("------------------------------");
            foreach (var line in rentals.PrintLines())
                sb.AppendLine(line);
        }
        sb.AppendLine("------------------------------");
        sb.AppendLine("NurCRM Kassa");
        return sb.ToString();
    }
}
