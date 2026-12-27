using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Данные аналитики за период — один расчёт на обе выгрузки (Excel и Word), чтобы
/// цифры в них не разошлись.</summary>
public sealed class AnalyticsReportData
{
    /// <summary>2026-10-31 (стресс-тест 1.17.68, п. 9): сервер не ответил (при включённой связи) — отчёт построен по истории этой кассы;
    /// экраны говорят «нет связи», а не «продаж нет».</summary>
    public bool ServerFailed { get; set; }

    public DateTime FromLocal { get; init; }
    public DateTime ToLocal { get; init; }

    // 2026-12-24 (аудит владельца №9, п. 2): итоги периода (выручка, скидки, бонусы, возвраты, списания, расходы, внесения, оплаты долгов, склад, выручка по дням,
    // сумма топа) — decimal: из них строятся выгрузки Excel/Word, и они должны сходиться со «Сводкой» до копейки (раньше double). ABC (доли) — по-прежнему double.
    public decimal Revenue { get; init; }
    public decimal Discounts { get; init; }

    /// <summary>2026-11-01 (В-03, аудит «10 из 10»): цифры сервера есть, а сумму скидок дочитать не удалось (чеков больше предела страниц
    /// или сбой посреди чтения) — «Скидки» в выгрузке неполные, и файл так и подписывает; раньше на 100 000 чеков молча выходил 0.</summary>
    public bool DiscountsIncomplete { get; init; }

    public decimal PointsRedeemed { get; init; }
    public decimal Returns { get; init; }
    public decimal WriteOffs { get; init; }
    public decimal Expenses { get; init; }
    /// <summary>2026-11-26: внесения в ящик за период по журналу этой кассы (сервер не ответил — других данных нет). Не выручка и не расход.</summary>
    public decimal CashDeposits { get; init; }
    public decimal DebtPayments { get; init; }

    /// <summary>06.12.2026 (владелец: «оплата долга — наличными или безналом»): разбивка для выгрузок; заполняет <see cref="BuildAsync"/> при full,
    /// null — выгрузка возьмёт журнал кассы (<see cref="DebtRepaymentsReport.Local"/>).</summary>
    public DebtRepaymentsReport? DebtRepayments { get; set; }
    public int ReceiptCount { get; init; }

    public decimal AverageReceipt => ReceiptCount > 0 ? Math.Round(Revenue / ReceiptCount, 2, MidpointRounding.AwayFromZero) : 0m;

    /// <summary>Выручка по дням — для столбчатой диаграммы «динамика продаж».</summary>
    public IReadOnlyList<(DateTime Day, decimal Revenue)> ByDay { get; init; } = [];

    /// <summary>Топ товаров по сумме продаж.</summary>
    public IReadOnlyList<(string Name, double Quantity, decimal Sum)> TopProducts { get; init; } = [];

    /// <summary>2026-10-28: сколько всего товаров с продажами за период (в <see cref="TopProducts"/> — не больше 1000 лучших) — для подписи «первые 20 из N».</summary>
    public int TopProductsTotal { get; init; }

    /// <summary>ABC-анализ товаров по выручке. Группа A — товары, дающие первые 80 % выручки,
    /// B — следующие 15 %, C — оставшиеся 5 %. Это классическое правило Парето: обычно небольшая
    /// часть ассортимента приносит основную выручку, и именно её нельзя допускать до нуля на
    /// складе, тогда как по группе C можно спокойно сокращать запас.</summary>
    public IReadOnlyList<AbcRow> Abc { get; init; } = [];

    /// <param name="ProductId">2026-12-23 (аудит владельца №3, п. 8): id товара — «Разбор товара» ищет историю по id, а не по названию (одноимённые товары не сливаются);
    /// у категорий и брендов — null (разбор не открывается).</param>
    /// <param name="Sum">2026-12-24 (аудит владельца №12, п. 9): мера среза — decimal (деньги без двоичных «хвостов»; у среза «по количеству» — штуки).</param>
    public sealed record AbcRow(
        string Name, double Quantity, decimal Sum, double Share, double Cumulative, string Group, string? ProductId = null);

    /// <summary>Один срез ABC: по чему группировали и что считали мерой.
    ///
    /// Срезов несколько не для красоты: товар может быть в группе A по выручке и в группе C по
    /// прибыли (дорогой товар с нулевой наценкой), и наоборот — дешёвый товар с огромным
    /// оборотом держит кассу, хотя в денежном топе его не видно. Решения по закупке принимают
    /// по разным срезам, поэтому они лежат рядом, а не подменяют друг друга.</summary>
    /// <param name="Key">Устойчивый код среза («revenue», «profit», …). Название переводится
    /// на язык интерфейса, поэтому искать срез по названию нельзя: на кыргызском поиск по
    /// слову «прибыли» ничего не найдёт.</param>
    /// <param name="IsMoney">Мера в деньгах или в штуках. Тоже отдельным полем, а не сравнением
    /// Unit со строкой «шт.» — по той же причине.</param>
    public sealed record AbcSlice(
        string Key,
        string Title,
        string Unit,
        bool IsMoney,
        string Hint,
        IReadOnlyList<AbcRow> Rows,
        IReadOnlyList<(string Group, int Count, decimal Sum, double Share)> Summary,
        IReadOnlyList<AbcRow>? Excluded = null);
    // 2026-12-23 (аудит владельца №3, п. 3): Excluded — товары среза «по прибыли» с прибылью ≤ 0 (группа «−»): в A/B/C не входят, но показываются и названы в пояснении,
    // чтобы итог групп не выдавался за валовую прибыль (раньше убыточные молча выбрасывались).

    /// <summary>Все срезы ABC в порядке показа.</summary>
    public IReadOnlyList<AbcSlice> AbcSlices { get; init; } = [];

    /// <summary>Коды срезов (<see cref="AbcSlice.Key"/>). Первые пять считаются по продажам за
    /// период; «stock» — по складу на сейчас и от периода не зависит (2026-09-27).</summary>
    public const string KeyRevenue = "revenue";
    public const string KeyProfit = "profit";
    public const string KeyQuantity = "quantity";
    public const string KeyCategory = "category";
    public const string KeyBrand = "brand";
    public const string KeyStock = "stock";

    /// <summary>Срез по коду или null, если его в отчёте нет (например, продаж за период не было).</summary>
    public AbcSlice? Slice(string key) => AbcSlices.FirstOrDefault(s => s.Key == key);

    /// <summary>Сводка по группам — сколько позиций и сколько денег в каждой.</summary>
    public IReadOnlyList<(string Group, int Count, decimal Sum, double Share)> AbcSummary { get; init; } = []; // 2026-12-24 (аудит владельца №12, п. 9): decimal

    /// <summary>Сезонность одного товара.
    ///
    /// Доли считаются ТОЛЬКО по тем месяцам, за которые вообще есть история продаж. Это не
    /// придирка: если касса работает с августа, то у любого товара «зимой продаж нет», и без
    /// этой оговорки весь ассортимент оказался бы летним. Месяцы без истории — не ноль, а
    /// «неизвестно», и они исключены из знаменателя.</summary>
    public sealed record SeasonRow(
        string Name,
        double TotalSum,
        IReadOnlyList<double> MonthShare,
        IReadOnlyList<double> SeasonShare,
        string PeakSeason,
        string PeakMonths,
        string QuietMonths,
        int MonthsWithSales,
        string Kind);

    /// <summary>Сезонность по всему магазину. Строится по ВСЕЙ локальной истории продаж, а не
    /// за выбранный период: за один месяц сезонность в принципе не видна.</summary>
    public sealed record SeasonalityReport(
        DateTime? FirstSale,
        DateTime? LastSale,
        int CoveredMonths,
        int CoveredSeasons,
        bool Reliable,
        string Note,
        IReadOnlyList<double> ShopMonthRevenue,
        IReadOnlyList<bool> MonthCovered,
        IReadOnlyList<SeasonRow> Rows);

    private static readonly SeasonalityReport EmptySeasonality =
        new(null, null, 0, 0, false, "", new double[12], new bool[12], []);

    /// <summary>Сезонность товаров за всю историю кассы.</summary>
    public SeasonalityReport Seasonality { get; init; } =
        new(null, null, 0, 0, false, "", new double[12], new bool[12], []);

    /// <summary>Остатки склада: что заканчивается (по дням запаса).</summary>
    public IReadOnlyList<(string Name, double Stock, double DailyRate, double DaysLeft)> Restock { get; init; } = [];

    public decimal StockValue { get; init; }
    public int StockPositions { get; init; }

    /// <summary>Цифры периода с сервера — те же, что показывает сайт (2026-09-28, сверка с вебом).
    ///
    /// Раньше выгрузка Excel/Word, ABC в «Сводке» программы владельца и раздел «ABC-анализ»
    /// считались только по локальной истории кассы (SoldLineItems), а экраны «Финансы» и «Сводка» —
    /// по серверу. За 28.09 выгрузка дала 153 052,97 / 40 чеков против 152 992,47 / 39 на экране:
    /// в локальную историю попадают продажи в долг (сервер их в выручку не берёт), строки,
    /// подтянутые с сервера, записывались по цене ДО скидки на строку (205 вместо 184,50), а
    /// «Скидки» брались только из локальной таблицы скидок на весь чек и показывали 0,00. ABC по
    /// локальной истории расходился с сайтом ещё сильнее (440 тыс. против 586 тыс.): история
    /// добиралась с сервера лишь по первой странице продаж.
    ///
    /// Теперь, когда сервер доступен, выручка, чеки, выручка по дням и возвраты берутся из вкладки
    /// «Продажи» сайта (tab=sales), товары, категории и бренды для топа и ABC — из вкладки «Товары»
    /// (tab=products), скидки — сумма discount_total оплаченных чеков периода. Без связи отчёт,
    /// как и раньше, считается по локальной истории.</summary>
    public sealed class ServerFigures
    {
        /// <param name="ProductId">Пусто у товаров, удалённых из каталога после продажи.</param>
        /// <remarks>2026-12-20 (ответ Умара, сервер в бою): <c>Cogs</c> — себестоимость проданного (сервер, по чекам периода), <c>GrossProfit</c> — прибыль (таблица top_products_by_profit),
        /// <c>ReturnedQty/ReturnedSum</c> — возвраты. null — старый сервер или нет права видеть закупку; тогда прибыль считается по <c>PurchasePrice</c> (это ТЕКУЩАЯ цена карточки) и подписывается «≈».</remarks>
        /// <remarks>2026-12-24 (аудит владельца №11, п. 7): деньги строки (выручка, закупка, себестоимость, возвраты, прибыль) — decimal из общего разборщика OwnerJsonMoney (было double).</remarks>
        public sealed record Product(string? ProductId, string Name, double Quantity, decimal Revenue, decimal PurchasePrice,
            decimal? Cogs = null, double? ReturnedQty = null, decimal? ReturnedSum = null, decimal? GrossProfit = null);

        /// <summary>Выручка периода — cards.revenue вкладки «Продажи»; null — вкладку не запрашивали.</summary>
        public decimal? Revenue { get; init; }

        public int? ReceiptCount { get; init; }

        /// <summary>«Документы» → «Возврат продажи»: возвраты, сделанные где угодно — на сайте, на
        /// любой кассе. Локальный журнал знает только свои.</summary>
        public decimal? Returns { get; init; }

        public IReadOnlyList<(DateTime Day, decimal Revenue)>? ByDay { get; init; }

        /// <summary>Сумма discount_total оплаченных чеков периода (скидки на строку и на весь чек, с
        /// любой кассы); null — не считали.</summary>
        public decimal? Discounts { get; init; }

        /// <summary>2026-11-01 (В-03): запрос был полным (с чтением скидок); тогда <c>Discounts == null</c> значит «не дочитали».</summary>
        public bool Full { get; init; }

        /// <summary>Все проданные за период товары (top_by_revenue без ограничения числа строк).</summary>
        public IReadOnlyList<Product> Products { get; init; } = [];

        // 2026-12-24 (аудит владельца №11, п. 7): выручка категорий и брендов — decimal (сумма по категориям сверяется с decimal-итогами без потери копеек)
        public IReadOnlyList<(string Name, double Quantity, decimal Revenue)> Categories { get; init; } = [];

        public IReadOnlyList<(string Name, double Quantity, decimal Revenue)> Brands { get; init; } = [];

        /// <summary>Скачивает цифры периода [from; to] (дни включительно).</summary>
        /// <param name="full">false — только товары (для ABC: один запрос, его можно делать
        /// после каждой продажи); true — ещё выручка, чеки, возвраты и скидки (для выгрузки).</param>
        public static async Task<ServerFigures?> FetchAsync(
            ISalesApiService api, DateTime fromLocal, DateTime toLocal, bool full, CancellationToken ct)
        {
            var from = fromLocal.Date;
            var to = toLocal.Date;

            var productsReport = await api.MarketProductsReportAsync(from, to, ct).ConfigureAwait(false);
            if (productsReport.ValueKind != JsonValueKind.Object
                || !productsReport.TryGetProperty("tables", out var tables)
                || tables.ValueKind != JsonValueKind.Object)
                return null;

            var products = ParseProducts(tables);

            var categories = Rows(tables, "categories")
                .Select(r => (Name: Text(r, "category") ?? "", Quantity: Num(r, "qty_sold"), Revenue: OwnerJsonMoney.Num(r, "revenue")))
                .Where(r => r.Name.Length > 0)
                .ToList();
            var brands = Rows(tables, "brands")
                .Select(r => (Name: Text(r, "brand") ?? "", Quantity: Num(r, "qty_sold"), Revenue: OwnerJsonMoney.Num(r, "revenue")))
                .Where(r => r.Name.Length > 0)
                .ToList();
            // 2026-10-20, аудит владельца: товаров меньше, чем продано (сервер обрезал список) — видно по сумме:
            // категории сервер отдаёт полностью. Пишем в журнал, чтобы не гадать, откуда «ABC по 20 товарам».
            var productsSum = products.Sum(p => p.Revenue);
            var categoriesSum = categories.Sum(c => c.Revenue);
            if (categoriesSum > 0 && productsSum < categoriesSum * 0.97m)
                PosLogger.Log($"Аналитика: сервер отдал товаров {products.Count} на {productsSum:0.##} при выручке категорий {categoriesSum:0.##} — список товаров неполный.", "WARNING");

            if (!full)
                return new ServerFigures { Products = products, Categories = categories, Brands = brands };

            var salesReport = await api.MarketSalesReportAsync(from, to, ct).ConfigureAwait(false);
            if (salesReport.ValueKind != JsonValueKind.Object
                || !salesReport.TryGetProperty("cards", out var cards)
                || cards.ValueKind != JsonValueKind.Object)
                return null;

            var byDay = new List<(DateTime Day, decimal Revenue)>();
            if (salesReport.TryGetProperty("charts", out var charts) && charts.ValueKind == JsonValueKind.Object)
            {
                foreach (var point in Rows(charts, "sales_dynamics"))
                {
                    if (DateTime.TryParse(Text(point, "date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                        byDay.Add((day.Date, OwnerJsonMoney.Num(point, "value")));
                }
            }

            decimal? returns = null;
            if (salesReport.TryGetProperty("tables", out var salesTables) && salesTables.ValueKind == JsonValueKind.Object)
            {
                foreach (var doc in Rows(salesTables, "documents"))
                {
                    if (OwnerReportRules.IsSaleReturnDocument(doc)) // 2026-12-24 (аудит владельца №9, п. 7): по коду документа, название — запасной путь
                        returns = OwnerJsonMoney.Num(doc, "sum");
                }
            }

            // 2026-09-28 (BE-09): возвраты периода — из списка возвратов сервера (сверено: те же
            // число и сумма, что «Документы → Возврат продажи»). Не ответил — цифра выше.
            if (await Api.NurCrmReportsApi.ReturnsTotalsAsync(from, to, ct).ConfigureAwait(false) is { } listedReturns)
                returns = listedReturns.Sum;

            return new ServerFigures
            {
                Revenue = OwnerJsonMoney.Num(cards, "revenue"),
                ReceiptCount = (int)Math.Round(Num(cards, "transactions")),
                Returns = returns,
                ByDay = byDay.OrderBy(d => d.Day).ToList(),
                Discounts = await SumDiscountsAsync(api, from, to, ct).ConfigureAwait(false),
                Full = true,
                Products = products,
                Categories = categories,
                Brands = brands,
            };
        }

        /// <summary>Скидки периода: у сайта отдельной цифры нет, поэтому складываем discount_total
        /// чеков, которые сайт считает выручкой (paid и partially_returned), — как плитка «Скидки»
        /// в «Продажах». null — список продаж не дочитан (тогда в отчёте останется локальная цифра).</summary>
        private static async Task<decimal?> SumDiscountsAsync(ISalesApiService api, DateTime from, DateTime to, CancellationToken ct)
        {
            // 2026-09-28: по 500 строк (сервер отдаёт до 500) и до 100 страниц — раньше 60 по 80
            // (4 800 чеков): у больших магазинов скидки за месяц считались не по всем чекам.
            // 2026-09-29, стресс-тест: страницы — по 3 сразу, как в «Финансах» (100 страниц одна за
            // другой — это минуты, выгрузка упиралась в свой тайм-аут и молча уходила на локальную
            // историю кассы). Упёрлись в предел — сумма неполная: null (в отчёте — локальная цифра
            // и запись в журнале), а не заниженная «сумма за период».
            const int pageSize = 500;
            // 2026-11-01 (В-03, аудит «10 из 10»): предел был 100 страниц (50 000 чеков) — на 100 000 чеков «Скидки за год» молча
            // выходили 0 (локальная история владельца пуста). Поднят до 300 страниц (150 000 чеков, ~1 мин при трёх страницах разом);
            // упёрлись и в него — null, и выгрузка подписывает «данные неполные».
            const int maxPages = 300;
            const int parallelPages = 3;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sum = 0m;
            // 2026-11-01 (приёмка, В-03): у скидок свой срок (100 с). Отмена по сроку ловится ЗДЕСЬ: иначе она поднималась до BuildAsync,
            // весь серверный отчёт становился null, и выгрузка строилась по пустой локальной истории владельца. Теперь — отчёт без скидок
            // (null → DiscountsIncomplete, «данные неполные»), остальное не падает.
            var callerCt = ct;
            using var own = CancellationTokenSource.CreateLinkedTokenSource(ct);
            own.CancelAfter(TimeSpan.FromSeconds(100));
            ct = own.Token;
            try
            {
                for (var first = 1; first <= maxPages; first += parallelPages)
                {
                    var batch = await Task.WhenAll(Enumerable
                            .Range(first, Math.Min(parallelPages, maxPages - first + 1))
                            .Select(page => api.PosSalesListAsync(page, pageSize, null, ct, dateFrom: from, dateToExclusive: to.AddDays(1))))
                        .ConfigureAwait(false);
                    foreach (var rows in batch)
                    {
                        var added = 0;
                        foreach (var row in rows)
                        {
                            var id = Text(row, "id") ?? "";
                            if (id.Length > 0 && !seen.Add(id))
                                continue;
                            added++;
                            var status = (Text(row, "status") ?? "").ToLowerInvariant();
                            if (status is "paid" or "partially_returned")
                                sum += OwnerJsonMoney.Num(row, "discount_total");
                        }

                        if (added == 0 || rows.Count < pageSize)
                            return sum;
                    }
                }

                PosLogger.Log($"Аналитика: скидки {from:dd.MM.yyyy}–{to:dd.MM.yyyy} не посчитаны — больше {maxPages * pageSize} чеков.", "WARNING");
                return null;
            }
            catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
            {
                // 2026-11-01 (code-review): ловим только собственный срок 100 с; отмену вызывающего (закрыли окно, сменили период) пробрасываем.
                PosLogger.Log($"Аналитика: скидки {from:dd.MM.yyyy}–{to:dd.MM.yyyy} не дочитаны за отведённое время — в отчёте «данные неполные».", "WARNING");
                return null;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Аналитика: скидки периода с сервера не получены: {ex.Message}", "WARNING");
                return null;
            }
        }

        /// <summary>Строки товаров вкладки «Товары» (tables). Отдельный метод — чтобы разбор проверялся тестами без сети.</summary>
        internal static List<Product> ParseProducts(JsonElement tables)
        {
            // 2026-12-20: прибыль и себестоимость по товару — из таблицы top_products_by_profit (cogs, gross_profit), если сервер её отдал; иначе из cogs строки выручки; иначе null.
            var profitRows = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var pr in Rows(tables, "top_products_by_profit"))
                if ((Text(pr, "product_id") ?? Text(pr, "name")) is { Length: > 0 } pk)
                    profitRows[pk] = pr;

            var products = new List<Product>();
            foreach (var row in RowsAny(tables, "top_products_by_revenue", "top_by_revenue"))
            {
                var name = Text(row, "name");
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var id = Text(row, "product_id");
                profitRows.TryGetValue(id is { Length: > 0 } ? id : name, out var pr);
                products.Add(new Product(
                    id,
                    name,
                    Num(row, "qty_sold"),
                    OwnerJsonMoney.Num(row, "revenue"), // 2026-12-24 (аудит владельца №11, п. 7): деньги — общий разборщик OwnerJsonMoney, decimal
                    OwnerJsonMoney.Num(row, "purchase_price"),
                    OwnerJsonMoney.NumOrNull(row, "cogs") ?? OwnerJsonMoney.NumOrNull(pr, "cogs"),
                    OptNum(row, "returned_qty"),
                    OwnerJsonMoney.NumOrNull(row, "returned_sum"),
                    OwnerJsonMoney.NumOrNull(pr, "gross_profit")));
            }
            return products;
        }

        private static IEnumerable<JsonElement> Rows(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray()
                : [];

        /// <summary>Первая из таблиц, где есть массив (имя таблицы у сервера менялось: top_by_revenue → top_products_by_revenue).</summary>
        private static IEnumerable<JsonElement> RowsAny(JsonElement parent, params string[] names)
        {
            foreach (var n in names)
                if (parent.TryGetProperty(n, out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
                    return list.EnumerateArray();
            return [];
        }

        /// <summary>Число поля; нет поля, JSON null или не число — null («неизвестно»: без права на закупку сервер присылает null, а это не 0).</summary>
        internal static double? OptNum(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v))
                return null;
            return v.ValueKind switch
            {
                JsonValueKind.Number => v.GetDouble(),
                JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d, // 2026-12-21: Float, не Any — «450,5» не должно стать 4505 (Any разрешает запятую как разделитель тысяч)
                _ => null,
            };
        }

        private static string? Text(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;

        // 2026-12-24 (аудит владельца №12, п. 9): общий разборщик денег OwnerJsonMoney (запятая — не разделитель: «450,5» не станет 4505)
        private static double Num(JsonElement obj, string name) => (double)OwnerJsonMoney.Num(obj, name);
    }

    /// <summary>Отчёт с цифрами сервера (как на сайте), если он доступен; без связи — по локальной
    /// истории, как <see cref="Build"/>. См. <see cref="ServerFigures"/>.</summary>
    /// <param name="full">true — для выгрузки (выручка, чеки, скидки, возвраты с сервера); false —
    /// только товары для ABC.</param>
    public static async Task<AnalyticsReportData> BuildAsync(
        ISalesApiService api, DateTime fromLocal, DateTime toLocal,
        bool includeSeasonality = true, bool full = false, CancellationToken ct = default)
    {
        ServerFigures? server = null;
        var serverFailed = false;
        // Касса работает без сервера — не ждём ответа, которого не будет.
        // 2026-09-29: и в аварии сервера (ServerOutageMonitor) — сразу по истории кассы.
        if (!OfflineModeHelper.SellLocally)
        {
            // Не дольше 20 с: ABC и выгрузка без сервера всё равно строятся — по истории кассы,
            // а общий тайм-аут запроса (55 с) заставил бы ждать почти минуту.
            // 2026-09-29, стресс-тест: выгрузке (full) — до 150 с. Она ещё листает список чеков ради
            // скидок (у большого магазина за квартал — сотня страниц), и за 20 с не успевала: отчёт
            // молча строился по локальной истории кассы — выручка, чеки и ABC расходились с экраном.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(full ? 150 : 20));
            try
            {
                server = await ServerFigures.FetchAsync(api, fromLocal, toLocal, full, timeout.Token).ConfigureAwait(false);
                serverFailed = server is null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Аналитика: сервер недоступен ({ex.Message}) — считаю по истории кассы.", "WARNING");
                serverFailed = true;
            }
        }
        else
        {
            // 2026-11-01 (В-27, аудит «10 из 10»): сервер не спрашивали (авария сервера или касса без связи) — данные только локальные.
            // В программе владельца истории продаж нет, и раздел писал «продаж нет»; теперь при пустых срезах он покажет
            // «Сервер недоступен / Повторить».
            serverFailed = true;
        }

        var built = await Task.Run(() => Build(fromLocal, toLocal, includeSeasonality, server), ct).ConfigureAwait(false);
        built.ServerFailed = serverFailed;
        // 06.12.2026: оплаты долгов наличными / безналом — только для выгрузки (ABC после каждой продажи их не запрашивает).
        if (full)
            built.DebtRepayments = await DebtRepaymentsReport.LoadAsync(fromLocal, toLocal, ct).ConfigureAwait(false);
        return built;
    }

    /// <summary>Собирает отчёт из локальных данных кассы. Всё считается на месте, без сети:
    /// выгрузку часто просят тогда, когда интернет уже недоступен, а цифры нужны те же, что
    /// на экране «Отчёты».</summary>
    /// <param name="includeSeasonality">Считать ли сезонность. Она читает ВСЮ историю продаж,
    /// а не выбранный период, поэтому нужна только там, где её показывают. Телеграм-бот и
    /// выгрузка ABC запрашивают отчёт часто и без неё — лишний полный проход по базе на каждый
    /// запрос там ни к чему.</param>
    /// <param name="server">Цифры сервера за тот же период (см. <see cref="BuildAsync"/>): чем они
    /// есть, тем и заменяют локальный расчёт. Бонусы, списания, расходы, оплаты долгов, остатки,
    /// прогноз пополнения и сезонность сервер не отдаёт — они всегда локальные.</param>
    public static AnalyticsReportData Build(
        DateTime fromLocal, DateTime toLocal, bool includeSeasonality = true, ServerFigures? server = null)
    {
        var fromUtc = fromLocal.Date.ToUniversalTime();
        var toUtc = toLocal.Date.AddDays(1).ToUniversalTime();

        var lines = SoldLineItemsStore.LoadWithPriceSince(fromUtc, toUtc);
        var adjustments = ClientLoyaltyStore.AdjustmentsBetween(fromUtc, toUtc);
        var events = ShiftEventsStore.TotalsBetween(fromUtc, toUtc);
        decimal Event(string kind) => events.TryGetValue(kind, out var v) ? Cents(v) : 0m;

        var gross = lines.Sum(l => LineSum(l.Quantity, l.UnitPrice));

        var byDay = lines
            .GroupBy(l => l.SoldAt.ToLocalTime().Date)
            .Select(g => (Day: g.Key, Revenue: g.Sum(x => LineSum(x.Quantity, x.UnitPrice))))
            .OrderBy(x => x.Day)
            .ToList();

        // 2026-10-28: раньше здесь был Take(20) — «Топ товаров» обрезался молча. Теперь хранятся до 1000 лучших и общее число (TopProductsTotal);
        // сколько показать, решает выгрузка / экран (по умолчанию 20, «первые 20 из N»).
        var topAll = server != null
            ? server.Products
                .Select(p => (Name: p.Name, Quantity: p.Quantity, Sum: p.Revenue))
                .OrderByDescending(x => x.Sum)
                .ToList()
            : lines
                .GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase)
                .Select(g => (
                    Name: g.First().ProductName,
                    Quantity: g.Sum(x => x.Quantity),
                    Sum: g.Sum(x => LineSum(x.Quantity, x.UnitPrice))))
                .OrderByDescending(x => x.Sum)
                .ToList();
        var top = topAll.Take(1000).ToList();

        var slices = server != null ? BuildServerAbcSlices(server) : BuildAbcSlices(lines);
        // Срез склада считается и без продаж за период, поэтому первым в списке может оказаться
        // он — сводку «по выручке» берём по коду, а не по номеру.
        var revenueSlice = slices.FirstOrDefault(s => s.Key == KeyRevenue);
        var abc = revenueSlice?.Rows ?? (IReadOnlyList<AbcRow>)[];

        return new AnalyticsReportData
        {
            FromLocal = fromLocal.Date,
            ToLocal = toLocal.Date,
            // С сервером — выручка сайта: уже за вычетом всех скидок, без долгов и отмен.
            Revenue = server?.Revenue ?? Math.Max(0m, gross - Cents(adjustments.Discounts)),
            // Сервер пишет оплату бонусами в ту же скидку чека — вычитаем её, как плитка «Скидки»
            // в «Продажах»: бонусы в отчёте отдельной строкой.
            Discounts = server?.Discounts is { } serverDiscounts
                ? Math.Max(0m, serverDiscounts - Cents(adjustments.PointsRedeemed))
                : Cents(adjustments.Discounts),
            DiscountsIncomplete = server is { Full: true, Discounts: null },
            PointsRedeemed = Cents(adjustments.PointsRedeemed),
            Returns = server?.Returns ?? Event(ShiftEventsStore.KindReturn),
            WriteOffs = Event(ShiftEventsStore.KindWriteOff),
            Expenses = Event(ShiftEventsStore.KindExpense),
            CashDeposits = Event(ShiftEventsStore.KindDeposit),
            // 2026-10-18: «Оплата долгов» в аналитике — все погашения (наличные и безнал), это не остаток ящика.
            DebtPayments = Event(ShiftEventsStore.KindDebtPayment) + Event(ShiftEventsStore.KindDebtPaymentNonCash),
            // Чек — это одна отметка времени: все строки одной продажи пишутся одним моментом.
            ReceiptCount = server?.ReceiptCount ?? lines.Select(l => l.SoldAt).Distinct().Count(),
            ByDay = server?.ByDay ?? byDay,
            TopProducts = top,
            TopProductsTotal = topAll.Count,
            Abc = abc,
            AbcSummary = revenueSlice?.Summary ?? [],
            AbcSlices = slices,
            Restock = BuildRestock(lines),
            Seasonality = includeSeasonality ? BuildSeasonality() : EmptySeasonality,
            StockValue = CatalogCacheService.Products.Sum(p => LineSum(p.Quantity, LocalCartService.ParsePrice(p.PriceLine))),
            StockPositions = CatalogCacheService.Products.Count,
        };
    }

    /// <summary>2026-12-24 (аудит владельца №9, п. 2): итог в double (журнал кассы, бонусы) → деньги decimal по копейкам.</summary>
    internal static decimal Cents(double v) => Math.Round(OwnerJsonMoney.FromDouble(v), 2, MidpointRounding.AwayFromZero);

    /// <summary>2026-12-24 (аудит владельца №9, п. 2): сумма строки «количество × цена» (в журнале кассы — double) — в decimal, складывается без «хвостов».</summary>
    internal static decimal LineSum(double quantity, double price) => OwnerJsonMoney.FromDouble(quantity) * OwnerJsonMoney.FromDouble(price);

    /// <summary>Месяцы попадают только в текст «пик»/«не продаётся», по ним ничего не ищется —
    /// поэтому их можно переводить прямо здесь. Кыргызские названия берём в привычной для
    /// магазинов форме (январь, февраль), а не в календарной (Үчтүн айы): кассир должен узнать
    /// месяц с первого взгляда.</summary>
    private static string[] MonthNames => Tr.T(
        "январь,февраль,март,апрель,май,июнь,июль,август,сентябрь,октябрь,ноябрь,декабрь",
        "январь,февраль,март,апрель,май,июнь,июль,август,сентябрь,октябрь,ноябрь,декабрь",
        "January,February,March,April,May,June,July,August,September,October,November,December",
        "ocak,şubat,mart,nisan,mayıs,haziran,temmuz,ağustos,eylül,ekim,kasım,aralık",
        "yanvar,fevral,mart,aprel,may,iyun,iyul,avgust,sentabr,oktabr,noyabr,dekabr").Split(',');

    /// <summary>Внутренний код сезона: по нему идёт отбор в разделе сезонности, поэтому он
    /// остаётся русским и переводится только на показ.</summary>
    private static readonly string[] SeasonNames = ["зима", "весна", "лето", "осень"];

    /// <summary>Сезон по номеру месяца: 0 — зима (12, 1, 2), 1 — весна, 2 — лето, 3 — осень.</summary>
    private static int SeasonOf(int month) => month switch
    {
        12 or 1 or 2 => 0,
        3 or 4 or 5 => 1,
        6 or 7 or 8 => 2,
        _ => 3,
    };

    /// <summary>2026-12-28: «этой кассы» — только в кассе; у владельца история общая по магазину.</summary>
    private static string NoLocalSalesText() => AppMode.IsOwner
        ? Tr.T("Продажи магазина на этот компьютер пока не загружены.", "Дүкөндүн сатуулары бул компьютерге азырынча жүктөлө элек.", "Shop sales have not been downloaded to this computer yet.", "Mağaza satışları bu bilgisayara henüz indirilmedi.", "Do'kon sotuvlari bu kompyuterga hali yuklanmagan.")
        : Tr.T("Продаж в истории этой кассы пока нет.", "Бул кассанын тарыхында сатуулар азырынча жок.", "There are no sales in this till's history yet.", "Bu kasanın geçmişinde henüz satış yok.", "Bu kassa tarixida hozircha sotuv yo'q.");

    /// <summary>Считает сезонность по всей локальной истории продаж.
    ///
    /// Главная ловушка этого отчёта — короткая история. Если касса работает три месяца, то
    /// формально каждый товар «продаётся только летом», и такой вывод хуже, чем его отсутствие:
    /// владелец по нему закупит не то. Поэтому здесь два уровня защиты. Первый: месяцы, за
    /// которые истории нет вообще, не считаются нулями и не входят в знаменатель. Второй: пока
    /// история не покрывает хотя бы два сезона, ни один товар не помечается сезонным — отчёт
    /// прямо говорит, сколько ещё копить.</summary>
    public static SeasonalityReport BuildSeasonality()
    {
        var earliest = SoldLineItemsStore.GetEarliestDate();
        if (earliest is null)
        {
            return new SeasonalityReport(
                null, null, 0, 0, false,
                NoLocalSalesText(), // 2026-12-23 (аудит владельца №4, дизайн): мимо перевода
                new double[12], new bool[12], []);
        }

        var lines = SoldLineItemsStore.LoadWithPriceSince(earliest.Value.AddDays(-1));
        if (lines.Count == 0)
        {
            return new SeasonalityReport(
                null, null, 0, 0, false,
                NoLocalSalesText(), // 2026-12-23 (аудит владельца №4, дизайн): мимо перевода
                new double[12], new bool[12], []);
        }

        var monthCovered = new bool[12];
        var shopMonth = new double[12];
        foreach (var line in lines)
        {
            var month = line.SoldAt.ToLocalTime().Month - 1;
            monthCovered[month] = true;
            shopMonth[month] += line.Quantity * line.UnitPrice;
        }

        var first = lines.Min(l => l.SoldAt).ToLocalTime();
        var last = lines.Max(l => l.SoldAt).ToLocalTime();
        var coveredMonths = monthCovered.Count(c => c);

        // 2026-12-23 (аудит владельца №4): сезонность — по истории продаж ЭТОЙ кассы (не по серверу), месяцы разных лет складываются — так и пишем
        // 2026-12-28: в программе владельца своих чеков нет — локальная история догружена с сервера (и не вся), «этой кассы» вводило в заблуждение
        var source = AppMode.IsOwner
            ? Tr.T("По продажам магазина, загруженным на этот компьютер (это не вся история), месяцы разных лет сложены. ", "Ушул компьютерге жүктөлгөн дүкөндүн сатуулары боюнча (бул бүт тарых эмес), ар кайсы жылдардын айлары кошулган. ", "From the shop sales downloaded to this computer (not the full history); the same months of different years are added up. ", "Bu bilgisayara indirilen mağaza satışlarına göre (geçmişin tamamı değil); farklı yılların aynı ayları toplanır. ", "Shu kompyuterga yuklangan do'kon sotuvlari bo'yicha (bu butun tarix emas), turli yillarning oylari qo'shilgan. ")
            : Tr.T("По истории продаж этой кассы, месяцы разных лет сложены. ", "Ушул кассанын сатуу тарыхы боюнча, ар кайсы жылдардын айлары кошулган. ", "From this till's sales history; the same months of different years are added up. ", "Bu kasanın satış geçmişine göre; farklı yılların aynı ayları toplanır. ", "Shu kassa sotuv tarixi bo'yicha, turli yillarning oylari qo'shilgan. ");
        var history = source
            + Tr.T("История", "Тарых", "History", "Geçmiş", "Tarix")
            + $": {first:dd.MM.yyyy} — {last:dd.MM.yyyy}, "
            + Tr.T("продажи есть в", "сатуулар", "sales in", "satışlar", "sotuvlar")
            + $" {coveredMonths} " + Tr.T("мес.", "айда болгон", "months", "ayı kapsıyor", "oyda bo'lgan").TrimEnd('.') + ". "; // 2026-12-28: было «3 мес..»
        return BuildSeasonalityCore(
            lines.GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase).Select(group =>
            {
                var byMonth = new double[12];
                foreach (var line in group)
                    byMonth[line.SoldAt.ToLocalTime().Month - 1] += line.Quantity * line.UnitPrice;
                return (group.First().ProductName, byMonth);
            }),
            monthCovered, shopMonth, first, last, history);
    }

    /// <summary>2026-12-26 (живая проверка владельца: «не работает сезонность» — в программе владельца своих продаж нет, таблица товаров была пуста):
    /// общий расчёт для истории кассы и для сервера. products — название и выручка товара по месяцам (0 = январь).</summary>
    private static SeasonalityReport BuildSeasonalityCore(IEnumerable<(string Name, double[] ByMonth)> products, bool[] monthCovered, double[] shopMonth,
        DateTime? first, DateTime? last, string history)
    {
        var coveredMonths = monthCovered.Count(c => c);
        var coveredSeasons = Enumerable.Range(0, 12)
            .Where(m => monthCovered[m])
            .Select(m => SeasonOf(m + 1))
            .Distinct()
            .Count();

        var reliable = coveredSeasons >= 2;

        var note = reliable
            ? history + Tr.T("Доли считаются только по этим месяцам: месяцы без истории — это «неизвестно», а не ноль.", "Үлүштөр ушул айлар боюнча гана эсептелет: тарыхы жок айлар — «белгисиз», нөл эмес.", "Shares are calculated over these months only: a month without history means “unknown”, not zero.", "Paylar yalnızca bu aylara göre hesaplanır: geçmişi olmayan aylar sıfır değil, «bilinmiyor» sayılır.", "Ulushlar faqat shu oylar bo'yicha hisoblanadi: tarixi yo'q oy — «noma'lum», nol emas.")
            : history + Tr.T("Для вывода о сезонности нужна история минимум за два сезона — иначе любой товар выглядит сезонным просто потому, что в другие месяцы касса ещё не работала. Ниже — распределение по месяцам как есть, без выводов.", "Мезгилдүүлүк боюнча тыянак чыгаруу үчүн кеминде эки сезондук тарых керек — болбосо ар кандай товар башка айларда касса иштебегендиктен эле мезгилдүү болуп көрүнөт. Төмөндө — айлар боюнча бөлүштүрүү кандай болсо ошондой, тыянаксыз.", "Seasonality can only be judged with at least two seasons of history — otherwise any product looks seasonal simply because the till was not running in the other months. Below is the month-by-month distribution as is, with no conclusions.", "Mevsimsellik hakkında sonuç çıkarmak için en az iki sezonluk geçmiş gerekir — aksi halde her ürün, kasa diğer aylarda henüz çalışmadığı için mevsimlik görünür. Aşağıda aylara göre dağılım yorum yapılmadan, olduğu gibi verilmiştir.", "Mavsumiylik haqida xulosa chiqarish uchun kamida ikki mavsumlik tarix kerak — aks holda har qanday mahsulot mavsumiy bo'lib ko'rinadi, chunki boshqa oylarda kassa hali ishlamagan. Quyida — oylar bo'yicha taqsimot o'z holicha, xulosasiz.");

        var rows = new List<SeasonRow>();
        foreach (var (productName, byMonth) in products)
        {
            var total = byMonth.Sum();
            if (total <= 0)
                continue;

            var monthShare = byMonth.Select(v => v / total * 100).ToArray();

            var seasonSums = new double[4];
            for (var m = 0; m < 12; m++)
                seasonSums[SeasonOf(m + 1)] += byMonth[m];
            var seasonShare = seasonSums.Select(v => v / total * 100).ToArray();

            var peakSeason = Array.IndexOf(seasonShare, seasonShare.Max());
            var monthsWithSales = byMonth.Count(v => v > 0);

            // Пик — месяцы, которые дают заметно больше среднего по покрытым месяцам.
            var average = 100.0 / Math.Max(1, coveredMonths);
            var peakMonths = Enumerable.Range(0, 12)
                .Where(m => monthCovered[m] && monthShare[m] >= average * 1.5)
                .Select(m => MonthNames[m])
                .ToList();

            // Тихие — только те месяцы, когда касса работала, а этот товар не продавался.
            var quietMonths = Enumerable.Range(0, 12)
                .Where(m => monthCovered[m] && byMonth[m] <= 0)
                .Select(m => MonthNames[m])
                .ToList();

            string kind;
            if (!reliable)
                kind = "Мало истории";
            else if (seasonShare[peakSeason] >= 55 && quietMonths.Count > 0)
                kind = "Сезонный";
            else
                kind = "Круглогодичный";

            rows.Add(new SeasonRow(
                Name: productName,
                TotalSum: total,
                MonthShare: monthShare,
                SeasonShare: seasonShare,
                PeakSeason: SeasonNames[peakSeason],
                PeakMonths: peakMonths.Count > 0 ? string.Join(", ", peakMonths) : "—",
                QuietMonths: quietMonths.Count > 0 ? string.Join(", ", quietMonths) : "—",
                MonthsWithSales: monthsWithSales,
                Kind: kind));
        }

        // Сезонные — наверх, внутри — по выручке: владельцу важнее крупные.
        rows = rows
            .OrderByDescending(r => r.Kind == "Сезонный")
            .ThenByDescending(r => r.TotalSum)
            .ToList();

        return new SeasonalityReport(
            first, last, coveredMonths, coveredSeasons, reliable, note, shopMonth, monthCovered, rows);
    }

    /// <summary>2026-12-26 (живая проверка владельца: «не работает сезонность»): сезонность по серверу NurCRM — продажи КАЖДОГО товара за каждый
    /// из 12 последних месяцев (вкладка «Товары» сайта, tab=products, без ограничения числа строк). Нужна программе владельца: своих продаж
    /// у неё нет, и таблица по истории «этой кассы» была пуста. months — начало месяца и товары за него; null — сервер за месяц не ответил
    /// («неизвестно», не ноль). Месяцы до первой продажи магазина — тоже «неизвестно».</summary>
    public static SeasonalityReport BuildSeasonalityFromServer(IReadOnlyList<(DateTime MonthStart, IReadOnlyList<ServerFigures.Product>? Products)> months, DateTime? today = null)
    {
        var monthCovered = new bool[12];
        var shopMonth = new double[12];
        var byProduct = new Dictionary<string, (string Name, double[] ByMonth)>(StringComparer.OrdinalIgnoreCase);
        DateTime? first = null, last = null;
        var started = false;
        // 2026-12-28: текущий месяц не закончился — это не «месяц с историей»: иначе товар, который в нём ещё не продавали, считался бы «тихим»
        var now = today ?? ServerClock.Today;
        var currentMonth = new DateTime(now.Year, now.Month, 1);
        var currentSales = false;
        foreach (var (monthStart, products) in months.OrderBy(m => m.MonthStart))
        {
            if (products is null)
                continue;
            if (monthStart >= currentMonth)
            {
                currentSales |= products.Any(p => p.Revenue > 0);
                continue;
            }
            var revenue = products.Sum(p => (double)p.Revenue);
            if (revenue > 0)
                started = true;
            if (!started)
                continue;
            var m = monthStart.Month - 1;
            monthCovered[m] = true;
            shopMonth[m] += revenue;
            first ??= monthStart;
            last = monthStart.AddMonths(1).AddDays(-1);
            foreach (var p in products)
            {
                if (p.Revenue <= 0)
                    continue;
                var key = p.ProductId is { Length: > 0 } id ? id : p.Name;
                if (!byProduct.TryGetValue(key, out var entry))
                    byProduct[key] = entry = (p.Name, new double[12]);
                entry.ByMonth[m] += (double)p.Revenue;
            }
        }

        if (!started)
            return new SeasonalityReport(null, null, 0, 0, false,
                currentSales
                    ? Tr.T("Полных месяцев с продажами пока нет: текущий месяц ещё не закончился.", "Сатуусу бар толук ай азырынча жок: учурдагы ай бүтө элек.", "No full month with sales yet: the current month is not over.", "Henüz satışlı tam bir ay yok: içinde bulunulan ay bitmedi.", "Sotuvli to'liq oy hali yo'q: joriy oy tugamagan.")
                    : Tr.T("За последние 12 месяцев продаж на сервере нет.", "Акыркы 12 айда серверде сатуулар жок.", "No sales on the server in the last 12 months.", "Son 12 ayda sunucuda satış yok.", "So'nggi 12 oyda serverda sotuvlar yo'q."),
                shopMonth, monthCovered, []);

        var coveredMonths = monthCovered.Count(c => c);
        var history = Tr.T("По продажам магазина на сервере NurCRM за последние 12 месяцев", "NurCRM сервериндеги дүкөндүн акыркы 12 айдагы сатуулары боюнча", "From the shop's sales on the NurCRM server over the last 12 months", "NurCRM sunucusundaki mağaza satışlarına göre, son 12 ay", "NurCRM serveridagi do'kon sotuvlari bo'yicha, so'nggi 12 oy")
            + $": {first:dd.MM.yyyy} — {last:dd.MM.yyyy}, "
            + Tr.T("продажи есть в", "сатуулар", "sales in", "satışlar", "sotuvlar")
            + $" {coveredMonths} " + Tr.T("мес.", "айда болгон", "months", "ayı kapsıyor", "oyda bo'lgan").TrimEnd('.') + ". "; // 2026-12-28: было «3 мес..»
        return BuildSeasonalityCore(byProduct.Values.Select(v => (v.Name, v.ByMonth)), monthCovered, shopMonth, first, last, history);
    }

    /// <summary>Готовит все срезы ABC за период.
    ///
    /// Себестоимость и категория/бренд берутся из каталога кассы по коду товара. Если товар
    /// удалили из каталога после продажи, себестоимости у него уже нет — такая строка в срез
    /// «по прибыли» не попадает, но остаётся в срезах по выручке и количеству. Молча считать
    /// её прибыль равной выручке нельзя: это завысило бы прибыль на всю сумму закупки.</summary>
    private static List<AbcSlice> BuildAbcSlices(
        IReadOnlyList<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> lines)
    {
        var slices = BuildSalesAbcSlices(lines);
        // Склад — последним: срезы продаж идут первыми, как и до его появления.
        if (BuildStockSlice() is { } stock)
            slices.Add(stock);
        return slices;
    }

    /// <summary>Срез «Склад по стоимости остатка» (2026-09-27): в каких товарах сейчас лежат
    /// деньги магазина. Стоимость позиции — остаток × закупочная цена.
    ///
    /// Товары без закупочной цены в срез не входят — по той же причине, что и в срезе «по
    /// прибыли»: подставить вместо неё цену продажи значило бы завысить их стоимость на всю
    /// наценку, и они встали бы выше товаров, у которых закупка указана честно. Сколько позиций
    /// так выпало, написано в пояснении среза: владелец должен видеть, что картина неполная.
    /// Услуги и комплекты тоже не считаются: у услуги нет остатка, а остаток комплекта — это
    /// остатки его составляющих, которые уже посчитаны каждая сама по себе.
    ///
    /// От периода срез не зависит — это снимок склада на сейчас. null — считать не из чего
    /// (на складе нет ни одной позиции с остатком и закупочной ценой).</summary>
    public static AbcSlice? BuildStockSlice()
    {
        // Копия массивом, а не перебор: каталог обновляется в UI-потоке, а расчёт идёт в фоне, и
        // перебор живого списка падал бы на «коллекция изменена».
        var inStock = CatalogCacheService.Products.ToArray()
            .Where(p => p is { Quantity: > 0, IsService: false, IsBundle: false })
            .ToList();
        var priced = inStock.Where(p => p.PurchasePrice > 0).ToList();
        var skipped = inStock.Count - priced.Count;

        var hint = Tr.T(
            "Остаток × закупочная цена: в каких товарах сейчас заморожены деньги магазина. Группа A — товары, в которых лежит 80 % стоимости склада. Это снимок склада на сейчас — от выбранного периода он не зависит.",
            "Калдык × сатып алуу баасы: дүкөндүн акчасы азыр кайсы товарларда байланып турат. A тобу — кампанын наркынын 80 %ын түзгөн товарлар. Бул кампанын азыркы абалы — тандалган мезгилге көз каранды эмес.",
            "Stock × purchase price: which products the shop's money is tied up in right now. Group A holds 80% of the inventory value. This is a snapshot of the stock right now and does not depend on the selected period.",
            "Stok × alış fiyatı: mağazanın parası şu anda hangi ürünlere bağlı. A grubu, depo değerinin %80'ini oluşturan ürünlerdir. Bu, deponun şu anki durumudur; seçilen döneme bağlı değildir.",
            "Qoldiq × xarid narxi: do'kon pullari hozir qaysi mahsulotlarda turib qolgan. A guruhi — ombor qiymatining 80 % ini tashkil etuvchi mahsulotlar. Bu omborning hozirgi holati — tanlangan davrga bog'liq emas.");
        if (skipped > 0)
        {
            hint += " " + Tr.T(
                $"Без закупочной цены — {skipped} поз., в расчёт они не вошли.",
                $"Сатып алуу баасы жок {skipped} позиция эсепке кирген жок.",
                $"{skipped} items without a purchase price were left out.",
                $"Alış fiyatı girilmemiş {skipped} kalem hesaba katılmadı.",
                $"Xarid narxi ko'rsatilmagan {skipped} ta pozitsiya hisobga kiritilmadi.");
        }

        var slice = BuildSlice(
            KeyStock,
            Tr.T("Склад по стоимости остатка", "Калдыктын наркы боюнча кампа", "Stock by inventory value", "Stok değerine göre depo", "Qoldiq qiymati bo'yicha ombor"),
            Tr.T("сом", "сом", "som", "som", "so'm"), isMoney: true,
            hint,
            priced.Select(p => (Name: p.Title, Quantity: p.Quantity, Value: LineSum(p.Quantity, p.PurchasePrice), Id: (string?)p.Id)));

        return slice.Rows.Count > 0 ? slice : null;
    }

    /// <summary>Пять срезов по продажам за период. Пусто, если продаж не было.</summary>
    private static List<AbcSlice> BuildSalesAbcSlices(
        IReadOnlyList<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> lines)
    {
        if (lines.Count == 0)
            return [];

        var catalog = CatalogById();
        CatalogProductTileVm? Card(string productId) =>
            catalog.TryGetValue(productId, out var card) ? card : null;

        // 2026-12-23 (аудит владельца №3): «Без категории» / «Без бренда» — на языке интерфейса; у строк товаров — id (п. 8, разбор по id).
        var noCategory = Tr.T("Без категории", "Категориясыз", "No category", "Kategorisiz", "Kategoriyasiz");
        var noBrand = Tr.T("Без бренда", "Брендсиз", "No brand", "Markasız", "Brendsiz");
        var unknownProfit = lines.Select(l => l.ProductId).Distinct(StringComparer.OrdinalIgnoreCase).Count(id => Card(id) is not { PurchasePrice: > 0 });
        return SalesSlices(
            lines.GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase)
                .Select(g => (
                    Name: g.First().ProductName,
                    Quantity: g.Sum(x => x.Quantity),
                    Value: g.Sum(x => LineSum(x.Quantity, x.UnitPrice)), // 2026-12-24 (аудит владельца №12, п. 9): деньги среза — decimal
                    Id: (string?)g.Key)),
            lines.GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase)
                .Where(g => Card(g.Key) is { PurchasePrice: > 0 })
                .Select(g =>
                {
                    var purchase = Card(g.Key)!.PurchasePrice;
                    return (
                        Name: g.First().ProductName,
                        Quantity: g.Sum(x => x.Quantity),
                        Value: g.Sum(x => LineSum(x.Quantity, x.UnitPrice) - LineSum(x.Quantity, purchase)),
                        Id: (string?)g.Key);
                }),
            lines.GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase)
                .Select(g => (
                    Name: g.First().ProductName,
                    Quantity: g.Sum(x => x.Quantity),
                    Value: QtyValue(g.Sum(x => x.Quantity)),
                    Id: (string?)g.Key)),
            lines.GroupBy(
                    l => Card(l.ProductId)?.Category is { Length: > 0 } c ? c : noCategory,
                    StringComparer.OrdinalIgnoreCase)
                .Select(g => (
                    Name: g.Key,
                    Quantity: g.Sum(x => x.Quantity),
                    Value: g.Sum(x => LineSum(x.Quantity, x.UnitPrice)),
                    Id: (string?)null)),
            lines.GroupBy(
                    l => Card(l.ProductId)?.Brand is { Length: > 0 } b ? b : noBrand,
                    StringComparer.OrdinalIgnoreCase)
                .Select(g => (
                    Name: g.Key,
                    Quantity: g.Sum(x => x.Quantity),
                    Value: g.Sum(x => LineSum(x.Quantity, x.UnitPrice)),
                    Id: (string?)null)),
            // 2026-12-20: локальный путь — запасной: закупка товара берётся ТЕКУЩАЯ из каталога (себестоимости проданного у кассы нет), прибыль подписана «≈»
            profitApprox: true, profitUnknown: unknownProfit);
    }

    /// <summary>Те же пять срезов, но по цифрам сервера — вкладке «Товары» сайта (2026-09-28): ABC
    /// в программе владельца и на сайте теперь считаются по одному правилу — только оплаченные
    /// чеки, выручка строки после скидки, все кассы компании. Категории и бренды — таблицы сайта
    /// как есть (сайт не относит к ним товары, удалённые из каталога). Прибыль — выручка минус
    /// количество × закупочная цена товара (с сервера, иначе из каталога кассы); товар без
    /// закупочной цены в срез прибыли не входит — как и в локальном расчёте. Плюс срез склада.</summary>
    internal static List<AbcSlice> BuildServerAbcSlices(ServerFigures server)
    {
        var slices = new List<AbcSlice>();
        if (server.Products.Count > 0)
        {
            var catalog = CatalogById();
            decimal Purchase(ServerFigures.Product p) =>
                p.PurchasePrice > 0 ? p.PurchasePrice
                : !string.IsNullOrEmpty(p.ProductId) && catalog.TryGetValue(p.ProductId, out var card) ? OwnerJsonMoney.FromDouble(card.PurchasePrice)
                : 0m;
            // 2026-12-20 (ответ Умара): прибыль товара — по себестоимости сервера (gross_profit, иначе revenue − cogs); purchase_price во вкладке — ТЕКУЩАЯ цена карточки,
            // поэтому он только запасной вариант (старый сервер / нет cogs) и такой срез подписывается «≈».
            // 2026-12-22 (аудит программы владельца 22.12, п. 4): запасной расчёт «количество × закупка» — через SaleLineCost.CatalogQtyCost, как в «По категориям»:
            // у товара «поштучно из упаковки» закупка карточки — за пачку, а сервер мог отдать штуки; без этого штучный товар уходил в большой минус. Единицу не узнать — прибыли нет (null), а не 0.
            // Счёт — в decimal (было double), в срез — как прежде числом.
            // 2026-12-23 (аудит владельца №3, п. 3): cogs = 0 у ПРОДАННОГО товара — «себестоимость не посчитана», как в чеке и «По категориям»
            // (OwnerReportRules.KnownCogs); тогда и gross_profit сервера (= выручка) не берём — дальше запасной расчёт по закупке с «≈» или «неизвестно».
            bool CogsZero(ServerFigures.Product p) => p.Cogs is not null && OwnerReportRules.KnownCogs(p.Cogs, p.Quantity) is null;
            decimal? ProfitOf(ServerFigures.Product p) // 2026-12-24 (аудит владельца №12, п. 9): decimal до самой строки среза
            {
                if (p.GrossProfit is { } gp && !CogsZero(p))
                    return gp;
                if (OwnerReportRules.KnownCogs(p.Cogs, p.Quantity) is { } cg)
                    return p.Revenue - cg;
                if (!(Purchase(p) > 0))
                    return null;
                var card = !string.IsNullOrEmpty(p.ProductId) && catalog.TryGetValue(p.ProductId, out var c) ? c : null;
                return SaleLineCost.CatalogQtyCost(p.Quantity, p.Revenue, Purchase(p), card) is { } cost
                    ? p.Revenue - cost
                    : null;
            }
            var profitApprox = server.Products.Any(p => ((p.GrossProfit is null && p.Cogs is null) || CogsZero(p)) && Purchase(p) > 0);
            var profitUnknown = server.Products.Count(p => ProfitOf(p) is null);

            slices = SalesSlices(
                server.Products.Select(p => (Name: p.Name, Quantity: p.Quantity, Value: p.Revenue, Id: p.ProductId)),
                server.Products
                    .Where(p => ProfitOf(p) is not null)
                    .Select(p => (Name: p.Name, Quantity: p.Quantity, Value: ProfitOf(p)!.Value, Id: p.ProductId)),
                server.Products.Select(p => (Name: p.Name, Quantity: p.Quantity, Value: QtyValue(p.Quantity), Id: p.ProductId)),
                server.Categories.Select(c => (Name: c.Name, Quantity: c.Quantity, Value: c.Revenue, Id: (string?)null)),
                server.Brands.Select(b => (Name: b.Name, Quantity: b.Quantity, Value: b.Revenue, Id: (string?)null)),
                profitApprox, profitUnknown, CategorySourceNote);
        }

        if (BuildStockSlice() is { } stock)
            slices.Add(stock);
        return slices;
    }

    private static Dictionary<string, CatalogProductTileVm> CatalogById()
    {
        var catalog = new Dictionary<string, CatalogProductTileVm>(StringComparer.OrdinalIgnoreCase);
        // Копия массивом: каталог обновляется в UI-потоке, а расчёт идёт в фоне.
        foreach (var product in CatalogCacheService.Products.ToArray())
        {
            if (!string.IsNullOrEmpty(product.Id))
                catalog[product.Id] = product;
        }

        // 2026-11-06 (удаление товара): товар, удалённый или отправленный в архив, из каталога ушёл, а его чеки в прошлых периодах остались — без закупки, категории и бренда
        // он выпадал из срезов «по прибыли», «по категориям» и «по брендам». Берём запомненные при удалении значения (RemovedProductMemory); живой каталог главнее.
        foreach (var gone in RemovedProductMemory.All())
        {
            if (!catalog.ContainsKey(gone.Id))
                catalog[gone.Id] = RemovedProductMemory.ToTile(gone);
        }

        return catalog;
    }

    /// <summary>2026-12-23 (аудит владельца №4, п. 4): срез «Категории» ABC — из отчёта товаров (только оплаченные чеки, без скидок на чек), а вкладка «По категориям» —
    /// из ABC сервера по категориям (с продажами в долг). Наборы чеков разные — суммы могут не совпасть; так и пишем в пояснении среза.</summary>
    public static string CategorySourceNote => Tr.T("Только оплаченные чеки, без продаж в долг и скидок на весь чек — поэтому суммы могут отличаться от вкладки «По категориям» (там продажи в долг входят).",
        "Төлөнгөн чектер гана, карызга сатуусуз жана бүт чекке арзандатуусуз — ошондуктан суммалар «Категориялар боюнча» өтмөгүнөн айырмаланышы мүмкүн (анда карызга сатуулар кирет).",
        "Paid receipts only, without credit sales and whole-receipt discounts — so the sums may differ from the “By category” tab (which includes credit sales).",
        "Yalnızca ödenmiş fişler, veresiye satışlar ve tüm fişe indirimler hariç — bu yüzden tutarlar «Kategorilere göre» sekmesinden farklı olabilir (orada veresiye dahil).",
        "Faqat to'langan cheklar, qarzga sotuvlar va butun chekka chegirmalarsiz — shuning uchun summalar «Kategoriyalar bo'yicha» yorlig'idan farq qilishi mumkin (u yerda qarzga sotuvlar kiradi).");

    /// <summary>Заголовки и пояснения пяти срезов продаж — общие для локального и серверного расчёта.</summary>
    private static List<AbcSlice> SalesSlices(
        IEnumerable<(string Name, double Quantity, decimal Value, string? Id)> byRevenue,
        IEnumerable<(string Name, double Quantity, decimal Value, string? Id)> byProfit,
        IEnumerable<(string Name, double Quantity, decimal Value, string? Id)> byQuantity,
        IEnumerable<(string Name, double Quantity, decimal Value, string? Id)> byCategory,
        IEnumerable<(string Name, double Quantity, decimal Value, string? Id)> byBrand,
        bool profitApprox = false, int profitUnknown = 0, string? categoryNote = null)
    {
        // 2026-12-23 (аудит владельца №3, п. 3): сколько товаров без себестоимости в срез прибыли не вошло — словами в пояснении.
        var unknownHint = profitUnknown > 0
            ? " " + Tr.T($"Себестоимость неизвестна у {profitUnknown} товаров — в срез прибыли они не вошли.", $"{profitUnknown} товардын өздүк баасы белгисиз — пайда кесилишине кирген жок.",
                $"Cost is unknown for {profitUnknown} products — they are not in the profit view.", $"{profitUnknown} ürünün maliyeti bilinmiyor — kâr görünümüne dahil edilmedi.",
                $"{profitUnknown} ta mahsulotning tannarxi noma'lum — foyda kesimiga kirmadi.")
            : "";
        // 2026-12-20: «≈» — прибыль посчитана по ТЕКУЩЕЙ закупке карточки (запасной путь), а не по себестоимости продаж
        var approxMark = profitApprox ? " ≈" : "";
        var approxHint = profitApprox ? " " + Tr.T("≈ — часть цифр по текущей закупочной цене карточки, а не по себестоимости продаж.", "≈ — бир бөлүк сандар сатуулардын өздүк баасы боюнча эмес, карточканын азыркы сатып алуу баасы боюнча.", "≈ — some figures use the card's CURRENT purchase price, not the cost of the sales.", "≈ — bazı rakamlar satışların maliyeti değil, kartın GÜNCEL alış fiyatıyla hesaplandı.", "≈ — ba'zi raqamlar sotuvlar tannarxi bo'yicha emas, kartochkaning HOZIRGI xarid narxi bo'yicha.") : "";
        return
        [
            BuildSlice(
                KeyRevenue,
                Tr.T("Товары по выручке", "Түшүм боюнча товарлар", "Products by revenue", "Ciroya göre ürünler", "Tushum bo'yicha mahsulotlar"),
                Tr.T("сом", "сом", "som", "som", "so'm"), isMoney: true,
                Tr.T("Где сосредоточены деньги магазина: группа A — товары, которые дают 80 % выручки.", "Дүкөндүн акчасы кайда топтолгон: A тобу — түшүмдүн 80 %ын берген товарлар.", "Where the shop's money is concentrated: group A is the products that bring 80% of revenue.", "Mağazanın parası nerede toplanıyor: A grubu, cironun %80'ini getiren ürünler.", "Do'kon pullari qayerda jamlangan: A guruhi — tushumning 80 % ini beradigan mahsulotlar."),
                byRevenue),

            BuildSlice(
                KeyProfit,
                Tr.T("Товары по прибыли", "Пайда боюнча товарлар", "Products by profit", "Kâra göre ürünler", "Foyda bo'yicha mahsulotlar") + approxMark,
                Tr.T("сом", "сом", "som", "som", "so'm"), isMoney: true,
                Tr.T("Выручка минус закупочная цена. Товар из группы A по выручке легко оказывается в C по прибыли.", "Түшүм минус сатып алуу баасы. Түшүм боюнча A тобундагы товар пайда боюнча оңой эле C тобуна түшүп калышы мүмкүн.", "Revenue minus the purchase price. A product in group A by revenue can easily end up in group C by profit.", "Ciro eksi alış fiyatı. Ciroda A grubundaki bir ürün, kârda kolayca C grubuna düşebilir.", "Tushum minus xarid narxi. Tushum bo'yicha A guruhidagi mahsulot foyda bo'yicha osongina C guruhiga tushib qolishi mumkin.") + approxHint + unknownHint,
                byProfit),

            BuildSlice(
                KeyQuantity,
                Tr.T("Товары по количеству", "Саны боюнча товарлар", "Products by quantity", "Adede göre ürünler", "Miqdor bo'yicha mahsulotlar"),
                Tr.T("шт.", "даана", "pcs", "adet", "dona"), isMoney: false,
                Tr.T("ABC по штукам, а не по деньгам: показывает товары, которые держат поток покупателей.", "Акча эмес, даана боюнча ABC: сатып алуучулардын агымын кармаган товарларды көрсөтөт.", "ABC by units rather than money: shows the products that keep customers coming.", "Para yerine adede göre ABC: müşteri akışını sağlayan ürünleri gösterir.", "Pul emas, dona bo'yicha ABC: xaridorlar oqimini ushlab turadigan mahsulotlarni ko'rsatadi."),
                byQuantity),

            // 2026-10-18, этап О4 (аудит «Продажи»): пояснения срезов простыми словами («Те же 80/15/5», «Классический ABC» — непонятно).
            BuildSlice(
                KeyCategory,
                Tr.T("Категории", "Категориялар", "Categories", "Kategoriler", "Kategoriyalar"),
                Tr.T("сом", "сом", "som", "som", "so'm"), isMoney: true,
                Tr.T("Какие категории дают основную выручку — их полки не должны пустеть.", "Кайсы категориялар негизги түшүмдү берет — алардын текчелери бош калбашы керек.", "Which categories bring most of the revenue — their shelves must never be empty.", "Hangi kategoriler cironun çoğunu getiriyor — rafları asla boş kalmamalı.", "Qaysi kategoriyalar asosiy tushumni beradi — ularning javonlari bo'sh qolmasligi kerak.")
                    + (categoryNote is null ? "" : " " + categoryNote),
                byCategory),

            BuildSlice(
                KeyBrand,
                Tr.T("Бренды", "Бренддер", "Brands", "Markalar", "Brendlar"),
                Tr.T("сом", "сом", "som", "som", "so'm"), isMoney: true,
                Tr.T("Кто из поставщиков-брендов реально делает выручку.", "Кайсы бренддер чындыгында түшүм алып келет.", "Which brands actually bring in the revenue.", "Hangi markalar gerçekten ciro getiriyor.", "Qaysi brend-yetkazib beruvchilar haqiqatan tushum keltiradi."),
                byBrand),
        ];
    }

    /// <summary>Общий расчёт одного среза: сортировка по убыванию меры, нарастающий итог,
    /// границы 80 / 95 %. Границы общепринятые; менять их «на глаз» не стоит, иначе отчёты
    /// разных периодов станут несравнимы.
    ///
    /// Считается по ВСЕМ позициям среза, а не по первым двадцати: смысл анализа именно в том,
    /// чтобы увидеть длинный хвост группы C, который в топ просто не попадает.</summary>
    private static AbcSlice BuildSlice(
        string key, string title, string unit, bool isMoney, string hint,
        IEnumerable<(string Name, double Quantity, decimal Value, string? Id)> source)
    {
        var all = source.ToList();
        var items = all
            .Where(x => x.Value > 0)
            .OrderByDescending(x => x.Value)
            .ToList();

        // 2026-12-23 (аудит владельца №3, п. 3): в срезе «по прибыли» товары с прибылью ≤ 0 не выбрасываются молча — отдельные строки «−» и сумма в пояснении:
        // итог групп A/B/C — только по прибыльным, валовая с убыточными — меньше.
        List<AbcRow>? excluded = null;
        if (key == KeyProfit)
        {
            var losses = all.Where(x => !(x.Value > 0)).OrderBy(x => x.Value).ToList();
            if (losses.Count > 0)
            {
                excluded = losses.Select(x => new AbcRow(x.Name, x.Quantity, x.Value, 0, 0, ExcludedGroup, x.Id)).ToList();
                var loss = losses.Sum(x => x.Value);
                var gross = items.Sum(x => x.Value) + loss;
                hint += " " + Tr.T(
                    $"Без прибыли или в убытке — {losses.Count} товаров на {MoneyText.Som(loss)}: в группы A/B/C они не входят (строки «−» внизу таблицы). Прибыль по всем товарам среза — {MoneyText.Som(gross)}.",
                    $"Пайдасыз же зыянда — {losses.Count} товар, {MoneyText.Som(loss)}: A/B/C топторуна кирбейт (таблицанын ылдыйында «−» саптары). Кесилиштеги бардык товарлардын пайдасы — {MoneyText.Som(gross)}.",
                    $"No profit or a loss — {losses.Count} products, {MoneyText.Som(loss)}: they are not in groups A/B/C (rows “−” at the bottom of the table). Profit of all products in the view — {MoneyText.Som(gross)}.",
                    $"Kârsız veya zararda — {losses.Count} ürün, {MoneyText.Som(loss)}: A/B/C gruplarına girmez (tablonun altındaki «−» satırları). Görünümdeki tüm ürünlerin kârı — {MoneyText.Som(gross)}.",
                    $"Foydasiz yoki zararda — {losses.Count} ta mahsulot, {MoneyText.Som(loss)}: A/B/C guruhlariga kirmaydi (jadval pastidagi «−» qatorlari). Kesimdagi barcha mahsulotlar foydasi — {MoneyText.Som(gross)}.");
            }
        }

        var total = items.Sum(x => x.Value);
        if (total <= 0)
            return new AbcSlice(key, title, unit, isMoney, hint, [], [], excluded);

        var rows = new List<AbcRow>(items.Count);
        var running = 0.0;
        foreach (var item in items)
        {
            var share = (double)(item.Value / total * 100m);
            // Группа — по доле ДО этой позиции (2026-09-25): позиция, которая сама пересекает
            // границу 80 %, остаётся в A. Раньше считалось по доле ПОСЛЕ неё, и товар с 27,7 %
            // выручки, стоявший вторым после товара с 69,3 %, попадал в C — «самые мелкие».
            var before = running;
            running += share;
            var group = before < 80.0 ? "A" : before < 95.0 ? "B" : "C";
            rows.Add(new AbcRow(item.Name, item.Quantity, item.Value, share, running, group, item.Id));
        }

        return new AbcSlice(key, title, unit, isMoney, hint, rows, BuildAbcSummary(rows), excluded);
    }

    /// <summary>2026-12-23: группа строк «без прибыли / в убытке» (<see cref="AbcSlice.Excluded"/>).</summary>
    public const string ExcludedGroup = "−";

    /// <summary>2026-12-24 (аудит владельца №12, п. 9): мера среза — decimal: склад «до копейки» с pnl, сумма групп A+B+C = итогу среза.</summary>
    internal static decimal QtyValue(double quantity) => double.IsFinite(quantity) && Math.Abs(quantity) < 7.9e27 ? OwnerJsonMoney.FromDouble(quantity) : 0m;

    private static List<(string Group, int Count, decimal Sum, double Share)> BuildAbcSummary(List<AbcRow> abc)
    {
        var total = abc.Sum(r => r.Sum);
        if (total <= 0)
            return [];

        return new[] { "A", "B", "C" }
            .Select(group =>
            {
                var rows = abc.Where(r => r.Group == group).ToList();
                var sum = rows.Sum(r => r.Sum); // 2026-12-24 (аудит владельца №11, п. 7; №12, п. 9): итог группы ABC — decimal
                return (Group: group, Count: rows.Count, Sum: sum, Share: (double)(sum / total * 100m));
            })
            .Where(x => x.Count > 0)
            .ToList();
    }

    /// <summary>На сколько дней хватит остатка при нынешней скорости продаж. Скорость считаем
    /// с ПЕРВОЙ известной продажи, а не за весь запрошенный период: если касса работает три
    /// дня, делить на тридцать нельзя — расход вышел бы вдесятеро заниженным.</summary>
    private static List<(string Name, double Stock, double DailyRate, double DaysLeft)> BuildRestock(
        IReadOnlyList<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> lines)
    {
        if (lines.Count == 0)
            return [];

        var earliest = lines.Min(l => l.SoldAt);
        var spanDays = Math.Max(1.0, (DateTime.UtcNow - earliest).TotalDays);

        var sold = lines
            .GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity), StringComparer.OrdinalIgnoreCase);

        var rows = new List<(string, double, double, double)>();
        foreach (var product in CatalogCacheService.Products.ToArray()) // 2026-11-06: копия — каталог обновляется в UI-потоке, перебор живого списка в фоне падал бы «коллекция изменена»
        {
            if (!sold.TryGetValue(product.Id, out var quantity) || quantity <= 0)
                continue;

            var rate = quantity / spanDays;
            if (rate <= 0)
                continue;

            rows.Add((product.Title, product.Quantity, rate, product.Quantity / rate));
        }

        return rows.OrderBy(r => r.Item4).Take(25).ToList();
    }
}
