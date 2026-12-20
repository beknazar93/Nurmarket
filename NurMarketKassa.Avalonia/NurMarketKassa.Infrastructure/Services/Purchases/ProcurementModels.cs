using System.Globalization;

namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», исполнитель A): записи-контракты ядра расчёта. Окно «ИИ-закупщик» (исполнитель C) берёт данные ТОЛЬКО из этих записей;
// сеть, окна и диск здесь не используются — расчёт чистый (ProcurementPlanner.Plan), вызывать его нужно в фоне.

/// <summary>Срок годности товара: дней, оценка ли это (по категории, <see cref="ExpiryEstimator"/>) и сколько штук истекает ДО приезда заказа (партии склада; в остаток не входят).</summary>
public sealed record ProcurementShelfLife(int Days, bool IsEstimate = false, double ExpiringBeforeArrivalQty = 0);

/// <summary>Товар поставщика для расчёта. Stock — остаток склада; Reserved — резерв с сервера (К-8, 0 если склад не включён); PurchasePrice 0 — цена закупки неизвестна
/// (строка попадёт в заказ с пометкой «нет цены»); MinQuantity — «минимальный остаток» карточки (для товаров без продаж); Archived — выведен/архив (в заказ не берём);
/// Rule — упаковка и мин. партия; AbcXyzClass — «AX»…«CZ» (null — без класса); ServerPerDay — скорость продаж из серверной рекомендации (<c>per_day</c>), запасной источник
/// при истории кассы меньше 14 дней.</summary>
public sealed record ProcurementProduct(string Id, string Name, string Unit, bool IsWeighted, double Stock, double PurchasePrice,
    double Reserved = 0, string? Category = null, double MinQuantity = 0, bool Archived = false, PlannerOrderRule? Rule = null,
    string? AbcXyzClass = null, ProcurementShelfLife? ShelfLife = null, double? ServerPerDay = null);

/// <summary>Поставщик: LeadDays — срок поставки L (дней), OrderEveryDays — интервал заказа C («заказываю раз в 7 дней»), MinOrderSum — мин. сумма заказа (0 — нет).</summary>
public sealed record ProcurementSupplier(string Id, string Name, int LeadDays, int OrderEveryDays, double MinOrderSum, string Phone = "");

/// <summary>Поставщик и его товары (последний поставщик из <c>last-suppliers</c> или назначенный владельцем — подбирает вызывающий).</summary>
public sealed record ProcurementSupplierInput(ProcurementSupplier Supplier, IReadOnlyList<ProcurementProduct> Products);

/// <summary>Метки строки (значки в таблице окна).</summary>
[Flags]
public enum ProcurementNotes
{
    None = 0,
    /// <summary>Скоропорт: количество ограничено сроком годности.</summary>
    Perishable = 1,
    /// <summary>Потолок по сроку годности сработал (заказ урезан).</summary>
    ShelfCapped = 2,
    /// <summary>Упаковка/мин. партия при округлении вверх превысили потолок — округлили вниз.</summary>
    PackRoundedDown = 4,
    /// <summary>Нет цены закупки (сумма строки 0).</summary>
    NoPrice = 8,
    /// <summary>Скорость взята из серверной рекомендации (истории кассы мало).</summary>
    FromServerRate = 16,
    /// <summary>Редкий товар: прогноз TSB, а не средняя.</summary>
    Rare = 32,
    /// <summary>Применена сезонность (год назад и/или ручной коэффициент).</summary>
    Seasonal = 64,
    /// <summary>Товар без продаж за 30 дней, заказан до «минимального остатка» карточки.</summary>
    MinCard = 128,
    /// <summary>Строка добавлена, чтобы дотянуть до минимальной суммы поставщика (вариант «а»).</summary>
    AddedForMinSum = 256,
    /// <summary>Срок годности — оценка по категории, а не точное значение.</summary>
    ShelfLifeEstimate = 512,
}

/// <summary>Числа «Почему столько?» (п. 2.12 ТЗ). Все цифры — из расчёта; <see cref="Text"/> — шаблон без ИИ, на языке интерфейса (ИИ только перефразирует, цифры те же).</summary>
public sealed record ProcurementExplanation(
    string Unit, double PerDay, int PeriodDays, int StockoutDays, int LeadDays, int OrderEveryDays, double SafetyDays,
    double SeasonFactor, double Demand, double Stock, double Reserved, double InTransit, double? Pack, double MinQty,
    double BeforeRules, double Qty, bool FromServerRate, bool Rare, int? ShelfLifeDays, bool ShelfLifeEstimate, double? ShelfMax, bool MinCard)
{
    /// <summary>Итого на горизонт со страховым запасом: «= 33» (спрос на L + C дней + запас), без вычета остатка.</summary>
    public string Text
    {
        get
        {
            var u = Unit.Length > 0 ? Unit : Tr.T("шт", "даана", "pcs", "adet", "dona");
            var parts = new List<string>();
            if (MinCard)
            {
                parts.Add(Tr.T($"Продаж за 30 дней нет. Остаток {F(Stock)} ниже минимального остатка карточки — заказываем до минимума: {F(Qty)} {u}.",
                    $"30 күндө сатуу жок. Калдык {F(Stock)} карточканын минималдуу калдыгынан төмөн — минимумга чейин заказ беребиз: {F(Qty)} {u}.",
                    $"No sales in 30 days. Stock {F(Stock)} is below the card minimum — ordering up to the minimum: {F(Qty)} {u}.",
                    $"30 günde satış yok. Stok {F(Stock)} kart minimumunun altında — minimuma kadar sipariş: {F(Qty)} {u}.",
                    $"30 kunda sotuv yo'q. Qoldiq {F(Stock)} kartadagi minimaldan past — minimumgacha buyurtma: {F(Qty)} {u}."));
                return string.Join(" ", parts);
            }
            var out0 = StockoutDays > 0
                ? Tr.T($", {StockoutDays} дн. не было на полке", $", {StockoutDays} күн текчеде болгон эмес", $", out of stock {StockoutDays} days", $", {StockoutDays} gün rafta yoktu", $", {StockoutDays} kun javonda yo'q edi")
                : "";
            parts.Add(Tr.T($"Продаётся {F(PerDay)} {u}/день ({PeriodDays} дн.{out0}).",
                $"Күнүнө {F(PerDay)} {u} сатылат ({PeriodDays} күн{out0}).",
                $"Sells {F(PerDay)} {u}/day ({PeriodDays} days{out0}).",
                $"Günde {F(PerDay)} {u} satılıyor ({PeriodDays} gün{out0}).",
                $"Kuniga {F(PerDay)} {u} sotiladi ({PeriodDays} kun{out0})."));
            if (FromServerRate)
                parts.Add(Tr.T("Скорость — по данным сервера (истории кассы мало).", "Ылдамдык — сервердин маалыматы боюнча (кассанын тарыхы аз).",
                    "Rate is from the server (little local history).", "Hız sunucu verisinden (yerel geçmiş az).", "Tezlik server ma'lumoti bo'yicha (kassa tarixi kam)."));
            if (Rare)
                parts.Add(Tr.T("Товар продаётся редко — прогноз TSB, а не средняя.", "Бул товар сейрек сатылат — орточо эмес, TSB божомолу.",
                    "Rarely sold item — TSB forecast, not the average.", "Nadir satılan ürün — ortalama değil TSB tahmini.", "Kam sotiladigan tovar — o'rtacha emas, TSB prognozi."));
            if (Math.Abs(SeasonFactor - 1) > 0.0005)
                parts.Add(Tr.T($"Сезонность ×{F(SeasonFactor)}.", $"Сезондуулук ×{F(SeasonFactor)}.", $"Seasonality ×{F(SeasonFactor)}.", $"Mevsimsellik ×{F(SeasonFactor)}.", $"Mavsumiylik ×{F(SeasonFactor)}."));
            parts.Add(Tr.T($"Поставка {LeadDays} дн. + до следующего заказа {OrderEveryDays} дн. + запас {F(SafetyDays)} дн. = {F(Demand)}.",
                $"Жеткирүү {LeadDays} күн + кийинки заказга чейин {OrderEveryDays} күн + запас {F(SafetyDays)} күн = {F(Demand)}.",
                $"Delivery {LeadDays} d + until next order {OrderEveryDays} d + safety {F(SafetyDays)} d = {F(Demand)}.",
                $"Teslimat {LeadDays} gün + sonraki siparişe {OrderEveryDays} gün + emniyet {F(SafetyDays)} gün = {F(Demand)}.",
                $"Yetkazish {LeadDays} kun + keyingi buyurtmagacha {OrderEveryDays} kun + zaxira {F(SafetyDays)} kun = {F(Demand)}."));
            var reserve = Reserved > 0.0005
                ? Tr.T($", резерв {F(Reserved)}", $", резерв {F(Reserved)}", $", reserved {F(Reserved)}", $", rezerv {F(Reserved)}", $", zaxira {F(Reserved)}")
                : "";
            parts.Add(Tr.T($"Есть {F(Stock)}{reserve}, едет {F(InTransit)}.", $"Бар {F(Stock)}{reserve}, жолдо {F(InTransit)}.",
                $"In stock {F(Stock)}{reserve}, on the way {F(InTransit)}.", $"Mevcut {F(Stock)}{reserve}, yolda {F(InTransit)}.", $"Bor {F(Stock)}{reserve}, yo'lda {F(InTransit)}."));
            if (ShelfLifeDays is { } s && ShelfMax is { } max)
            {
                var est = ShelfLifeEstimate ? Tr.T(" (оценка)", " (баалоо)", " (estimate)", " (tahmin)", " (taxmin)") : "";
                parts.Add(Tr.T($"Срок годности {s} дн.{est}: больше {F(Math.Max(0, max))} до срока не продастся.",
                    $"Жарактуулук мөөнөтү {s} күн{est}: {F(Math.Max(0, max))} ашыгын мөөнөткө чейин сатуу мүмкүн эмес.",
                    $"Shelf life {s} d{est}: more than {F(Math.Max(0, max))} will not sell in time.",
                    $"Raf ömrü {s} gün{est}: {F(Math.Max(0, max))} üzeri süresinde satılmaz.",
                    $"Yaroqlilik muddati {s} kun{est}: {F(Math.Max(0, max))} dan ortig'i muddatgacha sotilmaydi."));
            }
            if (Pack is { } pack && pack > 0)
                parts.Add(Tr.T($"Упаковка {F(pack)} → {F(Qty)}.", $"Таңгак {F(pack)} → {F(Qty)}.", $"Pack {F(pack)} → {F(Qty)}.", $"Paket {F(pack)} → {F(Qty)}.", $"Qadoq {F(pack)} → {F(Qty)}."));
            else
                parts.Add(Tr.T($"Заказать {F(Qty)} {u}.", $"Заказ: {F(Qty)} {u}.", $"Order {F(Qty)} {u}.", $"Sipariş: {F(Qty)} {u}.", $"Buyurtma: {F(Qty)} {u}."));
            return string.Join(" ", parts);
        }
    }

    private static string F(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>Строка плана закупки. Qty — сколько заказать (после упаковки, потолка скоропорта); Sum — Qty × Price (0 при <see cref="ProcurementNotes.NoPrice"/>);
/// DaysLeft — на сколько дней хватит остатка (null — продаж нет); IsCritical — кончится раньше, чем приедет заказ (≤ max(1, L) дней) — красная метка;
/// OrderEveryHintDays — «Заказывать чаще: каждые X дней» (только скоропорт, у которого срок годности меньше L + C).</summary>
public sealed record ProcurementLine(
    ProcurementProduct Product, double PerDay, double SeasonFactor, double Qty, double Price, double Sum, double? DaysLeft, double InTransit,
    double RawNeed, double? ShelfMax, int? OrderEveryHintDays, bool IsCritical, ProcurementNotes Notes, ProcurementExplanation Explanation)
{
    public bool NoPrice => (Notes & ProcurementNotes.NoPrice) != 0;
    public bool AddedForMinSum => (Notes & ProcurementNotes.AddedForMinSum) != 0;
}

/// <summary>Что делать с мин. суммой (п. 2.10): None — сумма достаточна/минимума нет; Fill — «а» добавить товары из добавочных строк; Wait — «б» подождать;
/// AsIs — «в» заказать как есть (есть критичные строки и добавить нечего). Предлагает агент, выбирает владелец (<see cref="ProcurementMinSumChoice"/>).</summary>
public enum ProcurementMinSumKind { None, Fill, Wait, AsIs }

/// <summary>Предложение по мин. сумме. Shortfall — сколько не хватает до минимума (по строкам без добавок). AddLines — добавочные строки для «а» (даже если они
/// не дотягивают до минимума — тогда Kind будет Wait/AsIs, а строки остаются для показа); TotalWithFill — сумма с добавками;
/// WaitDays / NextCheckDate — «ближайший товар кончится через X дн.» и когда проверить снова.</summary>
public sealed record ProcurementMinSumOffer(ProcurementMinSumKind Kind, double MinOrderSum, double Shortfall, IReadOnlyList<ProcurementLine> AddLines,
    double TotalWithFill, int WaitDays, DateTime? NextCheckDate);

/// <summary>Выбор владельца по мин. сумме для <see cref="ProcurementPlanner.Resolve"/>.</summary>
public enum ProcurementMinSumChoice { AsIs, Fill, Wait }

/// <summary>План по поставщику: строки «что заказать» (Qty &gt; 0; сначала критичные, потом по «хватит на»), сумма, предложение по мин. сумме.</summary>
public sealed record ProcurementSupplierPlan(ProcurementSupplier Supplier, IReadOnlyList<ProcurementLine> Lines, double Total, int CriticalCount,
    ProcurementMinSumOffer MinSum)
{
    public bool HasNoPriceLines => Lines.Any(l => l.NoPrice);
}

/// <summary>Входные данные расчёта. Sales — продажи ПК за нужный срок (для сезонности — за 13+ месяцев; иначе сезонность не включается), Receipts — приходы
/// (восстановление «дней без остатка»), InTransit — товар → «осталось принять» по отправленным заказам (<see cref="ProcurementPlanner.InTransit(IEnumerable{PurchaseOrder})"/>),
/// HistoryStartUtc — с какого момента на ПК есть история продаж (null — давно). Весовые коэффициенты дней недели считаются один раз на все продажи (ленивая инициализация).</summary>
public sealed class ProcurementContext
{
    public ProcurementContext(DateTime nowLocal, IReadOnlyList<PlannerSale> sales, IReadOnlyList<PlannerReceipt> receipts,
        IReadOnlyDictionary<string, double> inTransit, ProcurementSettings settings, DateTime? historyStartUtc = null)
    {
        NowLocal = nowLocal;
        Sales = sales;
        Receipts = receipts;
        InTransit = inTransit;
        Settings = settings;
        HistoryStartUtc = historyStartUtc;
        _salesBy = new Lazy<Dictionary<string, List<PlannerSale>>>(() => sales.GroupBy(s => s.ProductId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase));
        _receiptsBy = new Lazy<Dictionary<string, IReadOnlyList<PlannerReceipt>>>(() => receipts.GroupBy(r => r.ProductId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<PlannerReceipt>)g.ToList(), StringComparer.OrdinalIgnoreCase));
        _weights = new Lazy<double[]>(() => PlannerV2Math.WeekdayWeights(sales, nowLocal, 56, historyStartUtc));
    }

    public DateTime NowLocal { get; }
    public IReadOnlyList<PlannerSale> Sales { get; }
    public IReadOnlyList<PlannerReceipt> Receipts { get; }
    public IReadOnlyDictionary<string, double> InTransit { get; }
    public ProcurementSettings Settings { get; }
    public DateTime? HistoryStartUtc { get; }

    private readonly Lazy<Dictionary<string, List<PlannerSale>>> _salesBy;
    private readonly Lazy<Dictionary<string, IReadOnlyList<PlannerReceipt>>> _receiptsBy;
    private readonly Lazy<double[]> _weights;

    internal List<PlannerSale> SalesOf(string productId) => _salesBy.Value.TryGetValue(productId, out var l) ? l : new List<PlannerSale>();
    internal IReadOnlyList<PlannerReceipt> ReceiptsOf(string productId) => _receiptsBy.Value.TryGetValue(productId, out var l) ? l : Array.Empty<PlannerReceipt>();
    internal double[] Weights => _weights.Value;
    internal double InTransitOf(string productId) => InTransit.TryGetValue(productId, out var q) ? Math.Max(0, q) : 0;
}
