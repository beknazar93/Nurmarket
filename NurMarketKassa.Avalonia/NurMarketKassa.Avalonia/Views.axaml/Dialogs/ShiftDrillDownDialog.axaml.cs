using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>Подробный отчёт по одной плитке «Деталей смены» (2026-09-24): «Продажи», «Наличные»,
/// «Безналичные», «Долг», «Скидки» — чеки смены с товарами; «Возвраты», «Списания», «Расход»,
/// «Оплата долгов» — записи журнала смены кассы (ShiftEventsStore), из которых и сложена цифра.</summary>
public partial class ShiftDrillDownDialog : Window
{
    public const string KindSales = "sales";
    public const string KindCash = "cash";
    public const string KindCard = "card";
    public const string KindDebt = "debt";
    public const string KindDiscounts = "discounts";
    public const string KindReturns = "returns";
    public const string KindWriteOffs = "writeoffs";
    public const string KindExpense = "expense";
    public const string KindDebtPaid = "debtpaid";

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private sealed record Row(string Header, string TotalText, string Details)
    {
        public bool HasDetails => !string.IsNullOrWhiteSpace(Details);
    }

    private readonly ShiftModel? _shift;
    private readonly string _kind = KindSales;

    /// <summary>Чеки смены, которые окно «Детали смены» уже загружает (или загрузило) — чтобы
    /// каждая плитка не листала список продаж заново. null — загрузить самим.</summary>
    private readonly Task<List<ShiftReportData.ShiftSale>>? _saleRows;

    public ShiftDrillDownDialog() => InitializeComponent();

    /// <summary>2026-09-30, владелец: «сделай, чтобы на плитки нажималось, как в Z-отчётах, подробно».
    /// Режим «за период» для плиток «Финансов»: чеки и возвраты уже загружены окном «Финансы» —
    /// здесь только раскладка по плитке и товары чеков.</summary>
    private readonly IReadOnlyList<ShiftReportData.ShiftSale>? _periodSales;
    private readonly IReadOnlyList<(DateTime At, string Header, double Amount, string Details)>? _periodEvents;
    private bool IsPeriod => _periodSales != null;

    /// <summary>Товары дочитываются для чеков плитки, пока их не больше этого числа: за месяц большого
    /// магазина это тысячи запросов. Больше — показываем чеки без состава (суммы верные).</summary>
    private const int MaxPeriodReceiptsWithLines = 150;

    public ShiftDrillDownDialog(string kind, string subtitle,
        IReadOnlyList<ShiftReportData.ShiftSale> sales,
        IReadOnlyList<(DateTime At, string Header, double Amount, string Details)>? events = null) : this()
    {
        _kind = kind;
        _periodSales = sales;
        _periodEvents = events;
        Shell.Title = TitleFor(kind);
        Shell.Subtitle = subtitle;
        Opened += async (_, _) => await LoadAsync();
    }

    public ShiftDrillDownDialog(ShiftModel shift, string kind, Task<List<ShiftReportData.ShiftSale>>? saleRows = null) : this()
    {
        _shift = shift;
        _kind = kind;
        _saleRows = saleRows;
        Shell.Title = TitleFor(kind);
        // 2026-11-26 (владелец, фото «Оплата долгов»: «Смена 76EE49C5» кассиру непонятна): в заголовке — «Смена от 24.11.2026 13:42» (дата открытия), код смены не показываем;
        // 2026-12-05: и без даты открытия код не показываем.
        var opened = shift.OpenedAt is { } openedAt ? openedAt.ToString("dd.MM.yyyy HH:mm") : null;
        Shell.Subtitle = (opened is not null
                ? Tr.T($"Смена от {opened} — ", $"{opened} ачылган смена — ", $"Shift from {opened} — ", $"{opened} tarihli vardiya — ", $"{opened} dagi smena — ")
                : ReadableNames.Shift(null) + " — ")
            + (shift.ClosedAt is { } closed ? closed.ToString("dd.MM.yyyy HH:mm") : Tr.T("сейчас", "азыр", "now", "şu an", "hozir"));
        Opened += async (_, _) => await LoadAsync();
    }

    private static string TitleFor(string kind) => kind switch
    {
        KindCash => Tr.T("Наличные", "Накталай", "Cash", "Nakit", "Naqd"),
        KindCard => Tr.T("Безналичные", "Накталай эмес", "Cashless", "Nakitsiz", "Naqdsiz"),
        KindDebt => Tr.T("Продажи в долг", "Карызга сатуулар", "Sales on credit", "Veresiye satışlar", "Qarzga sotuvlar"),
        KindDiscounts => Tr.T("Скидки", "Арзандатуулар", "Discounts", "İndirimler", "Chegirmalar"),
        KindReturns => Tr.T("Возвраты", "Кайтаруулар", "Returns", "İadeler", "Qaytarishlar"),
        KindWriteOffs => Tr.T("Списания", "Эсептен чыгаруулар", "Write-offs", "Düşümler", "Hisobdan chiqarishlar"),
        KindExpense => Tr.T("Расход", "Чыгаша", "Expense", "Gider", "Xarajat"),
        KindDebtPaid => Tr.T("Оплата долгов", "Карыздарды төлөө", "Debt payments", "Borç ödemeleri", "Qarz to'lovlari"),
        _ => Tr.T("Продажи", "Сатуулар", "Sales", "Satışlar", "Sotuvlar"),
    };

    private static string Money(double value) => value.ToString("N2", Ru) + " " + Tr.T("сом", "сом", "som", "som", "so'm");

    internal static string MethodText(string method) => method.ToLowerInvariant() switch // 2026-12-05: и для списков вкладок карточки смены
    {
        "cash" => Tr.T("наличные", "накталай", "cash", "nakit", "naqd"),
        "transfer" or "card" or "qr" or "noncash" or "cashless" or "bank" => Tr.T("безналичные", "накталай эмес", "cashless", "nakitsiz", "naqdsiz"), // 2026-11-29: qr — тоже безнал
        "debt" => Tr.T("в долг", "карызга", "on credit", "veresiye", "qarzga"),
        "mixed" => Tr.T("смешанная", "аралаш", "mixed", "karışık", "aralash"),
        _ => string.IsNullOrWhiteSpace(method) ? "—" : method,
    };

    private async Task LoadAsync()
    {
        if (_shift is null && !IsPeriod)
            return;

        SummaryText.Text = Tr.T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");
        LoadingBar.IsVisible = true;
        try
        {
            var rows = _kind is KindReturns or KindWriteOffs or KindExpense or KindDebtPaid
                ? IsPeriod ? LoadPeriodEvents() : LoadEvents()
                : await LoadSalesAsync();
            RowsList.ItemsSource = rows.Rows;
            SummaryText.Text = rows.Rows.Count == 0
                ? IsPeriod
                    ? Tr.T("За этот период записей нет.", "Бул мезгилде жазуулар жок.", "No records for this period.", "Bu dönemde kayıt yok.", "Bu davrda yozuvlar yo'q.")
                    : Tr.T("За эту смену записей нет.", "Бул сменада жазуулар жок.", "No records for this shift.", "Bu vardiyada kayıt yok.", "Bu smenada yozuvlar yo'q.")
                : rows.Summary;
            // 2026-10-18, второй круг ревью: у оплаты долгов смены итог — раздельно «наличными» (= плитка) и «безналом»
            // (_debtFooter), без общей суммы, которая с плиткой не совпадает.
            FooterText.Text = rows.Rows.Count == 0 ? ""
                : _kind == KindDebtPaid && !IsPeriod ? _debtFooter
                : Tr.T("Итого: ", "Жыйынтык: ", "Total: ", "Toplam: ", "Jami: ") + Money(rows.Total);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт смены ({_kind}) не загружен: {ex}", "SHIFTS");
            SummaryText.Text = Tr.T("Не удалось загрузить отчёт: ", "Отчётту жүктөө мүмкүн болгон жок: ", "Could not load the report: ", "Rapor yüklenemedi: ", "Hisobotni yuklab bo'lmadi: ") + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
        }
        finally
        {
            LoadingBar.IsVisible = false;
        }
    }

    private async Task<(List<Row> Rows, string Summary, double Total)> LoadSalesAsync()
    {
        var sales = IsPeriod
            ? _periodSales!.ToList()
            : await (_saleRows ?? ShiftReportData.LoadSaleRowsAsync(_shift!.Id, _shift.OpenedAt, _shift.ClosedAt));
        sales = sales.Where(s => !string.Equals(s.Status, "canceled", StringComparison.OrdinalIgnoreCase)).ToList();

        IEnumerable<ShiftReportData.ShiftSale> picked = _kind switch
        {
            KindCash => sales.Where(s => s.PaymentMethod is "cash" or "mixed" && s.Status != "debt"),
            // За период способы оплаты — любые банки (mbank, bakai, online…): «безнал» = не наличные и не долг.
            KindCard when IsPeriod => sales.Where(s => s.PaymentMethod is not ("cash" or "debt" or "")),
            // 2026-11-29: card и qr (ключи сервера от других устройств) и банки (mbank, optima …) — тоже безнал: раньше такие чеки не попадали под плитку «Безналичные».
            KindCard => sales.Where(s => NurMarketKassa.Core.Application.PaymentMethodKinds.IsNonCash(s.PaymentMethod) || s.PaymentMethod is "mixed"),
            KindDebt => sales.Where(s => ShiftCardData.IsDebtSale(s.Status, s.PaymentMethod, s.Debt)), // 2026-12-05: то же правило у вкладки «Долги»
            KindDiscounts => sales.Where(s => s.Discount > 0.005),
            _ => sales,
        };
        // Товары — только для чеков этой плитки, а не для всех чеков смены.
        var pickedList = picked.ToList();
        var withLines = !IsPeriod || pickedList.Count <= MaxPeriodReceiptsWithLines;
        var list = withLines ? await ShiftReportData.AttachLinesAsync(pickedList) : pickedList;

        var rows = list.Select(s =>
        {
            var receiptNo = StaffNames.Clean(s.Number) ?? ReadableNames.NoNumber(); // 2026-12-05: не обрезок служебного кода
            // За период — ещё и дата; время чеков «Финансов» уже местное.
            var when = IsPeriod ? s.CreatedAt.ToString("dd.MM HH:mm") : s.CreatedAt.ToLocalTime().ToString("HH:mm");
            var header = Tr.T($"{when} · чек {receiptNo} · {MethodText(s.PaymentMethod)}",
                $"{when} · чек {receiptNo} · {MethodText(s.PaymentMethod)}",
                $"{when} · receipt {receiptNo} · {MethodText(s.PaymentMethod)}",
                $"{when} · fiş {receiptNo} · {MethodText(s.PaymentMethod)}",
                $"{when} · chek {receiptNo} · {MethodText(s.PaymentMethod)}");
            if (s.Status == "debt")
                header += Tr.T(" · долг", " · карыз", " · debt", " · borç", " · qarz");
            if (s.Discount > 0.005)
                header += Tr.T(" · скидка ", " · арзандатуу ", " · discount ", " · indirim ", " · chegirma ") + Money(s.Discount);
            if (!string.IsNullOrWhiteSpace(s.Cashier))
                header += " · " + s.Cashier;

            var details = !withLines ? ""
                : s.Lines.Count == 0
                ? Tr.T("товары чека не загрузились", "чектин товарлары жүктөлгөн жок", "receipt items did not load", "fiş ürünleri yüklenemedi", "chek mahsulotlari yuklanmadi")
                : string.Join("\n", s.Lines.Select(l =>
                    $"{l.Name} — {l.Quantity.ToString("0.###", Ru)} × {l.Price.ToString("N2", Ru)} = {(l.Quantity * l.Price).ToString("N2", Ru)}"));
            var amount = _kind == KindDiscounts ? s.Discount : _kind == KindDebt && s.Debt > 0.005 ? s.Debt : s.Total;
            return new Row(header, Money(amount), details);
        }).ToList();

        var total = _kind == KindDiscounts ? list.Sum(s => s.Discount)
            : _kind == KindDebt ? list.Sum(s => s.Debt > 0.005 ? s.Debt : s.Total)
            : list.Sum(s => s.Total);
        var units = list.Sum(s => s.Lines.Sum(l => l.Quantity));
        var unitsText = units.ToString("0.###", Ru);
        var totalText = Money(total);
        var summary = Tr.T($"Чеков: {list.Count} · товаров: {unitsText} ед. · на сумму {totalText}",
            $"Чектер: {list.Count} · товарлар: {unitsText} бирд. · суммасы {totalText}",
            $"Receipts: {list.Count} · quantity: {unitsText} · total {totalText}",
            $"Fiş: {list.Count} · ürün: {unitsText} birim · toplam {totalText}",
            $"Cheklar: {list.Count} · mahsulotlar: {unitsText} birlik · jami {totalText}");

        // Товары по итогам — что именно ушло за эту категорию.
        var byProduct = list.SelectMany(s => s.Lines)
            .GroupBy(l => l.Name)
            .Select(g =>
            {
                var qty = g.Sum(l => l.Quantity).ToString("0.###", Ru);
                var sum = g.Sum(l => l.Quantity * l.Price).ToString("N2", Ru);
                return Tr.T($"{g.Key} — {qty} ед. на {sum}",
                    $"{g.Key} — {qty} бирд., суммасы {sum}",
                    $"{g.Key} — {qty} units for {sum}",
                    $"{g.Key} — {qty} birim, toplam {sum}",
                    $"{g.Key} — {qty} birlik, jami {sum}");
            })
            .ToList();
        if (byProduct.Count > 0)
            rows.Insert(0, new Row(IsPeriod
                    ? Tr.T("Товары за период в этом разделе", "Бул бөлүмдөгү мезгилдин товарлары", "Products in this section for the period", "Bu bölümdeki dönemin ürünleri", "Ushbu bo'limdagi davr mahsulotlari")
                    : Tr.T("Товары за смену в этом разделе", "Бул бөлүмдөгү сменанын товарлары", "Products in this section for the shift", "Bu bölümdeki vardiya ürünleri", "Ushbu bo'limdagi smena mahsulotlari"),
                "", string.Join("\n", byProduct)));
        else if (!withLines)
            rows.Insert(0, new Row(Tr.T($"Чеков больше {MaxPeriodReceiptsWithLines} — состав не показан, выберите период короче (например, «Сегодня»).",
                    $"Чектер {MaxPeriodReceiptsWithLines} дөн көп — курамы көрсөтүлгөн жок, кыскараак мезгилди тандаңыз (мисалы, «Бүгүн»).",
                    $"More than {MaxPeriodReceiptsWithLines} receipts — items are not shown; choose a shorter period (for example, “Today”).",
                    $"{MaxPeriodReceiptsWithLines} fişten fazla — içerik gösterilmedi, daha kısa bir dönem seçin (örneğin «Bugün»).",
                    $"Cheklar {MaxPeriodReceiptsWithLines} tadan ko'p — tarkibi ko'rsatilmadi, qisqaroq davrni tanlang (masalan, «Bugun»)."), "", ""));

        return (rows, summary, total);
    }

    /// <summary>2026-10-18, второй круг ревью: итог расшифровки оплаты долгов — наличными / безналом.</summary>
    private string _debtFooter = "";

    private (List<Row> Rows, string Summary, double Total) LoadEvents()
    {
        var kind = _kind switch
        {
            KindReturns => ShiftEventsStore.KindReturn,
            KindWriteOffs => ShiftEventsStore.KindWriteOff,
            KindExpense => ShiftEventsStore.KindExpense,
            _ => ShiftEventsStore.KindDebtPayment,
        };

        // 2026-10-18, ревью: у оплаты долгов — и наличные, и безнал (свой вид события); способ подписывается при показе.
        // 2026-11-26: source_id нужен списку «Оплата долгов» — по нему видно, что две части ушли одной смешанной оплатой (ShiftEventText.MixGroupOf).
        var events = ShiftEventsStore.ListDetailedForShift(_shift!.Id, kind)
            .Select(e => (e.CreatedAt, e.Amount, e.Note, NonCash: false, e.SourceId)).ToList();
        if (kind == ShiftEventsStore.KindDebtPayment)
            events = events
                .Concat(ShiftEventsStore.ListDetailedForShift(_shift!.Id, ShiftEventsStore.KindDebtPaymentNonCash).Select(e => (e.CreatedAt, e.Amount, e.Note, NonCash: true, e.SourceId)))
                .OrderBy(e => e.CreatedAt).ToList();
        string TimeText(DateTime at) => at == DateTime.MinValue ? "—" : at.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        List<Row> rows;
        if (kind == ShiftEventsStore.KindDebtPayment)
        {
            // 2026-11-26 (владелец): у каждой оплаты долга — способ «Наличными» / «Безналом» / «Смешанно» (40 наличными + 60 безналом за один раз — одна строка).
            rows = ShiftEventText.BuildDebtRows(events).Select(r => new Row(TimeText(r.At), Money(r.Amount), r.Details)).ToList();
        }
        else if (kind == ShiftEventsStore.KindReturn)
        {
            // 2026-11-26 (владелец, фото «Возвраты»: «cash=119.75;noncash=0.00;debt=454.25» — внутренний код): время, номер чека, что возвращено, и как —
            // «Наличными 119,75 · В счёт долга 454,25». Номер и товары — из журнала возвратов по чекам (нет записи — только способ).
            rows = LocalReturnRows(_shift!.Id).Select(r => new Row(TimeText(r.At), Money(r.Amount), r.Details)).ToList();
        }
        else
        {
            rows = events.Select(e => new Row(TimeText(e.CreatedAt), Money(e.Amount), e.Note ?? "")).ToList();
        }
        if (kind == ShiftEventsStore.KindDebtPayment)
        {
            // 2026-10-18, второй круг ревью: наличные (= плитка «Оплата долгов») и безнал — отдельно.
            var cashText = Money(events.Where(e => !e.NonCash).Sum(e => e.Amount));
            var nonCashText = Money(events.Where(e => e.NonCash).Sum(e => e.Amount));
            _debtFooter = Tr.T($"Наличными: {cashText} · безналом: {nonCashText}", $"Накталай: {cashText} · накталай эмес: {nonCashText}",
                $"Cash: {cashText} · non-cash: {nonCashText}", $"Nakit: {cashText} · nakitsiz: {nonCashText}", $"Naqd: {cashText} · naqd emas: {nonCashText}");
            return (rows, Tr.T($"Записей: {events.Count} · наличными: {cashText} · безналом: {nonCashText}",
                $"Жазуулар: {events.Count} · накталай: {cashText} · накталай эмес: {nonCashText}",
                $"Records: {events.Count} · cash: {cashText} · non-cash: {nonCashText}",
                $"Kayıt: {events.Count} · nakit: {cashText} · nakitsiz: {nonCashText}",
                $"Yozuvlar: {events.Count} · naqd: {cashText} · naqd emas: {nonCashText}"),
                events.Where(e => !e.NonCash).Sum(e => e.Amount));
        }
        var total = events.Sum(e => e.Amount);
        var totalText = Money(total);
        return (rows, Tr.T($"Записей: {events.Count} · на сумму {totalText}",
            $"Жазуулар: {events.Count} · суммасы {totalText}",
            $"Records: {events.Count} · total {totalText}",
            $"Kayıt: {events.Count} · toplam {totalText}",
            $"Yozuvlar: {events.Count} · jami {totalText}"), total);
    }

    /// <summary>2026-12-05: возвраты смены по журналу этой кассы (время UTC, сумма, как вернули) — общие с вкладкой «Возвраты» карточки смены.</summary>
    internal static List<(DateTime At, double Amount, string Details)> LocalReturnRows(string shiftId) =>
        ShiftEventsStore.ListDetailedForShift(shiftId, ShiftEventsStore.KindReturn).Select(e =>
        {
            var ledger = ShiftEventText.SaleIdFromSource(e.SourceId) is { } saleId ? SaleReturnLedger.Get(saleId) : null;
            var refund = ShiftEventText.FindRefund(ledger, e.CreatedAt, e.Amount);
            return (e.CreatedAt, e.Amount, ShiftEventText.ReturnDetails(e.Note, e.Amount, ledger?.Number, refund?.Lines));
        }).ToList();

    /// <summary>2026-12-05: оплаты долгов смены по журналу этой кассы (наличные и безнал, смешанная — одной строкой) — для вкладки «Долги» карточки смены.</summary>
    internal static List<ShiftEventText.DebtRow> LocalDebtRows(string shiftId) =>
        ShiftEventText.BuildDebtRows(
            ShiftEventsStore.ListDetailedForShift(shiftId, ShiftEventsStore.KindDebtPayment).Select(e => (e.CreatedAt, e.Amount, (string?)e.Note, NonCash: false, (string?)e.SourceId))
                .Concat(ShiftEventsStore.ListDetailedForShift(shiftId, ShiftEventsStore.KindDebtPaymentNonCash).Select(e => (e.CreatedAt, e.Amount, (string?)e.Note, NonCash: true, (string?)e.SourceId))));

    /// <summary>Возвраты за период — уже загруженные окном «Финансы» (сервер, pos/returns).</summary>
    private (List<Row> Rows, string Summary, double Total) LoadPeriodEvents()
    {
        var events = _periodEvents ?? [];
        var rows = events.OrderByDescending(e => e.At).Select(e => new Row(e.Header, Money(e.Amount), e.Details)).ToList();
        var total = events.Sum(e => e.Amount);
        var totalText = Money(total);
        return (rows, Tr.T($"Записей: {events.Count} · на сумму {totalText}",
            $"Жазуулар: {events.Count} · суммасы {totalText}",
            $"Records: {events.Count} · total {totalText}",
            $"Kayıt: {events.Count} · toplam {totalText}",
            $"Yozuvlar: {events.Count} · jami {totalText}"), total);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
