using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;

namespace NurMarketKassa.Services.Api;

/// <summary>2026-11-01 (контрольное ревью): ОДИН запрос GET api/main/capabilities/, один разбор и один кэш для всех признаков сервера — receipt_delete, receipt_edit(+_discount, _sale_price),
/// showcase_* и т. д. (раньше SupplierApiService и ShowcaseCapabilities спрашивали отдельно и по-разному разбирали). Кэш 10 минут (ошибка запроса — 1 минута) и ПРИВЯЗАН К АККАУНТУ:
/// ключ = LastDataAccountKey + id компании; после смены аккаунта/выхода (<see cref="Reset"/>, AccountDataIsolation) чужие признаки не показываются. Разбор понимает массив строк,
/// объект «имя → true», вложенное features / capabilities; неожиданная форма ответа — один раз WARNING в журнал.</summary>
public static class ServerCapabilities
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailTtl = TimeSpan.FromMinutes(1);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    // 2026-11-06 (аудит №5, Л5-01): Stale = список остался с прошлого раза (последний известный): последнее обновление не удалось или список взят с диска.
    // Ok = список пригоден для Has()/Cached(). Сбой обновления НЕ заменяет хороший список пустым.
    private static (DateTime At, string Account, HashSet<string> Features, bool Ok, bool Stale)? _cache;
    private static string? _diskTriedFor;
    private static bool _shapeWarned;
    private static Exception? _lastError;

    internal static string AccountKey() => (UserPreferences.Instance.LastDataAccountKey ?? "") + "|" + (CompanyInfoService.LastCompany?.Id ?? "");

    /// <summary>2026-11-19: список признаков получен впервые или изменился (вызывается из потока запроса — подписчик сам переходит в UI-поток).</summary>
    public static event Action? Changed;

    /// <summary>Забыть признаки (смена аккаунта, выход).</summary>
    public static void Reset()
    {
        _plan = null;
        _cache = null;
        _diskTriedFor = null; // 2026-11-06: после смены аккаунта список нового аккаунта снова ищется на диске
    }

    // 2026-11-20 (ответ Умара 20.11, В.2): тариф компании из capabilities.plan — «Мини», «Старт» и т. д. Привязан к аккаунту, как список признаков; нет плана/другой аккаунт — null.
    private static (string Account, PlanInfo? Plan)? _plan;

    /// <summary>Тариф компании (последний ответ capabilities этого аккаунта); null — ответа ещё не было, плана нет (нет компании или тарифа) или аккаунт другой.</summary>
    public static PlanInfo? Plan => _plan is { } p && p.Account == AccountKey() ? p.Plan : null;

    // 2026-11-05 (сервер ceba67c): имена новых признаков — в одном месте.
    public const string DebtReturnDrawerCash = "debt_return_drawer_cash";
    /// <summary>2026-12-10 (ответ Умара 10.12, купоны в бою): сервер сам хранит и считает скидочные купоны (promo_code в pos/checkout/, pos/coupons/, promo-codes/). С признаком купоны идут через сервер; локальный реестр и журнал — запасной путь для старого сервера.</summary>
    public const string Coupons = "coupons";
    public const string CheckoutBranch = "checkout_branch";
    public const string CheckoutLinesMerged = "checkout_lines_merged";
    /// <summary>2026-12-11 (аудит 11.12, п. 1): pos/checkout/ принимает в строке sale_package (поштучно из пачки). Сервер на 11.12 НЕ выкатил поддержку и признака пока нет —
    /// попросить у бэкенда признак pos_checkout_sale_package в users/capabilities/ → features. Без него чек с пачкой идёт прежним старым путём (тело без sale_package).
    /// 2026-12-21 (ответ Умара 21.12): этого признака сервер не завёл — поддержку sale_package объявляет <see cref="PosLinesIndex"/> (QuickCheckoutBody.SalePackageSupported).</summary>
    public const string PosCheckoutSalePackage = "pos_checkout_sale_package";
    /// <summary>2026-12-11: синоним <see cref="PosCheckoutSalePackage"/> на случай другого имени у сервера.</summary>
    public const string CheckoutSalePackage = "checkout_sale_package";
    /// <summary>2026-12-21 (ответ Умара 21.12, выложено ln2112): pos/quote/ lines[] — index (номер строки запроса, с учётом упаковки) и sale_package; pos/checkout/ items[] — sale_package,
    /// index (первая строка запроса) и indexes (все строки запроса, слитые в эту). Custom-строки — index = null. Порядок строк ответа может отличаться от запроса.</summary>
    public const string PosLinesIndex = "pos_lines_index";
    public const string CheckoutBelowCostWarning = "checkout_below_cost_warning";
    public const string WeightLineTotalFloor = "weight_line_total_floor";
    /// <summary>2026-11-26 (ответ Умара): весовая строка pos/checkout принимает <c>line_total</c> — точную сумму строки при весе до грамма («По сумме» в окне «Взвесить»).</summary>
    public const string WeightLineTotal = "weight_line_total";
    public const string ReceiptDelete = "receipt_delete";
    public const string ReceiptVersionRequired = "receipt_version_required";
    public const string RentalIdempotency = "rental_idempotency";
    public const string ProductsArchivedFilter = "products_archived_filter";
    public const string IdempotencyLookupBonusTransfers = "idempotency_lookup_bonus_transfers";
    /// <summary>2026-11-06: сервер отдаёт каталог тем и видов кассы Маркетплейса (api/main/marketplace/themes/, пакеты по праву «куплено»). Без признака касса показывает только свои темы.</summary>
    public const string MarketplaceThemes = "marketplace_themes";
    /// <summary>2026-11-10 (ТЗ «правка и аннулирование возвратных накладных 24 ч»): сервер умеет править/аннулировать возврат поставщику по PIN руководителя
    /// (поля can_edit/editable_until, PATCH, void, history). Контракт предложен нами (docs/Отчеты/«ТЗ Умару — правка и аннулирование возвратных накладных 24 ч.md»), сервером не подтверждён.</summary>
    public const string SupplierReturnEdit24h = "supplier_return_edit_24h";
    /// <summary>2026-11-26 (ответ Умара 05.11, п. 1): возврат поставщику с compensation=debt_offset сам уменьшает долг прихода (метка «receipt:…» разбирается в обоих видах, переплата не создаётся).
    /// С признаком карточка поставщика не пишет «сервер пока не уменьшает долг по такому возврату».</summary>
    public const string SupplierReturnDebtOffsetV2 = "supplier_return_debt_offset_v2";
    /// <summary>2026-11-10: то же для возврата от клиента (pos/returns).</summary>
    public const string PosReturnEdit24h = "pos_return_edit_24h";
    /// <summary>2026-11-12 (ХМ2, ТЗ бэкенду Б-52): флаг компании company_flags.hardware_2026_11 — сервер принимает дробное quantity у обычного (не весового) товара и проверяет шаг/минимум.
    /// Включает дробное количество в «Хозтоварах» (QuantityRules.Active); без флага касса ведёт себя как раньше.</summary>
    public const string Hardware202611 = "hardware_2026_11";
    /// <summary>2026-11-13 (сервер apl1311+sn1311, «Сервер 13.11 — серийные номера, гарантия, Электроника»): флаг компании company_flags.electronics_2026_11 — сервер проверяет серийные номера в продаже
    /// (serial_already_sold / serial_count_mismatch / serial_duplicate_in_line / serial_too_long), отдаёт serial_numbers и warranty_until в чеке и поиск serials/. Включается компании в company/addons/ (как hardware_2026_11);
    /// без флага касса серийники на сервер не шлёт (они остаются в местном журнале), как раньше.</summary>
    public const string Electronics202611 = "electronics_2026_11";

    // 2026-11-19 (ответ бэкенда «склад К-4 К-5 К-8»): склад «10 из 10». Включается для компании на сервере (PUT settings/stock/); без признаков касса и программа владельца работают как раньше.
    /// <summary>К-4: партии товара (GET products/{id}/batches/), allocations в строке чека.</summary>
    public const string StockBatches = "stock_batches";
    /// <summary>2026-12-21 (ответ Умара): прибыль по партиям считает сервер — GET analytics/batches/ и итоги sales_qty/revenue/cogs/gross_profit в products/{id}/batches/.</summary>
    public const string BatchProfit = "batch_profit";
    /// <summary>К-4: себестоимость по партиям (FIFO/FEFO).</summary>
    public const string CostingFifo = "costing_fifo";
    /// <summary>К-5: срок годности и номер партии в строке прихода; stock/expiring/ считает по партиям.</summary>
    public const string ExpiryBatches = "expiry_batches";
    /// <summary>К-5: политика продажи из просроченной партии (settings/stock/: expired_sale_policy allow|warn|block).</summary>
    public const string ExpiredSalePolicy = "expired_sale_policy";
    /// <summary>К-8: резервы (reservations/), поля reserved/available у товара, политика reserved_sale_policy.</summary>
    public const string Reservations = "reservations";
    /// <summary>2026-11-20 (ответ Умара 20.11, В.4): серверный «заказ покупателя» api/main/customer-orders/ (резерв, предоплата, выдача, отмена). Касса берёт серверные заказы в «Заказы под клиента» только при этом признаке.</summary>
    public const string CustomerOrders = "customer_orders";
    /// <summary>2026-11-19 (ответ Умара 19.11, п. 5): сервер принимает офлайн-чек старше 7 суток (до 90) по accept_late + X-Confirm-Token из users/auth/pin/verify/.
    /// Без признака кнопка «Подтвердить отправку…» в «Неотправленном» не показывается (прежнее поведение).</summary>
    public const string OfflineAcceptLate = "offline_accept_late";
    /// <summary>2026-11-19 (ответ Умара 19.11, раздел 2): оплата подписки магазином через ELQR (users/billing/…). Экран «Подписка» показывается только при признаке (дальше — config.available).</summary>
    public const string BillingElqr = "billing_elqr";
    /// <summary>2026-11-20 (ответ Умара 19.11, «Ответы Умара 19.11 — закупка, признаки»): GET stock/balance/ — остатки по ведомости. Форма ответа и фильтр по товару Умаром не описаны
    /// (в ТЗ «Склад 10 из 10» — отчёт «остатки на дату»), поэтому касса пока признак только знает; чтение остатка оттуда включим после ответа (вопрос в отчёте «Синхронизация», волна А, С4).</summary>
    public const string StockBalance = "stock_balance";
    /// <summary>2026-12-17: GET stock/turnover/?date_from=&amp;date_to= — оборотная ведомость (ТМЗ): остаток на начало, приход, расход, остаток на конец по товарам за период.
    /// Ответ Умара 17.12: запрос уже есть на сервере (from/to, количество без себестоимости, complete/ledger_since), признак stock_turnover он подтвердит вместе с реализацией — поэтому окно «Отчёт по ТМЗ» за признаком НЕ прячется и запрашивает всегда; 404/405/501 — честная заглушка. Касса себестоимость не считает.</summary>
    public const string StockTurnover = "stock_turnover";
    /// <summary>2026-12-25: переводы денег между кассами и сейфом (POST/GET construction/cashboxes/transfers/, отмена …/void/). Без признака кнопок перевода нет (CashTransferFeature).</summary>
    public const string FinanceTransfers = "finance_transfers";
    /// <summary>2026-12-17 (сфера «Аптека»): справочник лекарств (Госреестр КР / ЭБД ndb.med.kg) на сервере — поиск при создании товара. Запрошен у Умара, признака пока нет:
    /// без него касса ничего из справочника не показывает (<see cref="NurMarketKassa.Services.PharmacyProfile.DrugReferenceAvailable"/>). Имя признака — предположение, уточнить у сервера.</summary>
    public const string DrugReference = "drug_reference";
    /// <summary>2026-11-19 (ответ Умара 19.11, п. 1): construction/shifts/?month=YYYY-MM&amp;page_size=100 — смены месяца одним запросом (~1 с). Без признака табель листает историю страницами.</summary>
    public const string ShiftsMonthFilter = "shifts_month_filter";
    /// <summary>2026-11-19: то же по датам (?date_from=&amp;date_to=), есть с 03.11.</summary>
    public const string ShiftsDateFilter = "shifts_date_filter";

    // 2026-11-27 (ответ Умара «Конструктор акций Ф1 + pos/quote/», prm2711): без признаков касса и программа владельца работают как раньше.
    /// <summary>Конструктор акций v2: promotions/ (CRUD, start/pause/resume/finish, preview, report) и pos/promotions/active/ для кассы (локальный расчёт по разделу 4).</summary>
    public const string PromotionsV2 = "promotions_v2";
    /// <summary>POST pos/quote/ — предпросмотр чека (итог сервера до копейки, applied[], hints[], warnings[]) и expected_total в pos/checkout/ (409 total_mismatch).</summary>
    public const string PosQuote = "pos_quote";

    // 2026-11-26 (ответ Умара 26.11, «Бот-продавец, этап 1»): признаки в users/capabilities/ → features. Без признака раздел в программе владельца скрыт.
    /// <summary>Раздел «Бот-продавец»: настройки seller_config и «Проверить бота» (test-ai as=customer).</summary>
    public const string BotSeller = "bot_seller";
    /// <summary>Окно «Диалоги бота»: список, «Взять» / «Вернуть боту» (telegram-bot/dialogs/).</summary>
    public const string BotHandoff = "bot_handoff";
    /// <summary>Отчёт по продажам бота (telegram-bot/sales-stats/).</summary>
    public const string BotSalesStats = "bot_sales_stats";
    /// <summary>2026-11-26 (Ф2): торг бота-продавца — блок «Торг» в настройках, правила по товарам, «Проверить торг», журнал оферт, блок в отчёте.</summary>
    public const string BotBargain = "bot_bargain";

    // 2026-11-28 (ответ Умара 28.11, сервер bdg2811): вход кассира по QR-бейджу на сервере. Без признаков касса входит прежней локальной схемой (CashierBadgeLogin).
    /// <summary>Сервер умеет вход/выпуск/отзыв QR-бейджей: POST users/auth/badge/, users/employees/{id}/badges/.</summary>
    public const string BadgeLogin = "badge_login";
    /// <summary>У компании вход по QR-бейджу включён (подключён kassa-badge: тариф, пробный период или покупка).</summary>
    public const string BadgeLoginEnabled = "badge_login_enabled";

    // 2026-12-23 (выкатка сервера 24.12): новое включается по признакам, а не по дате.
    /// <summary>Штуки из пачки: остаток держится на целом числе штук.</summary>
    public const string PackPiecesExact = "pack_pieces_exact";
    /// <summary>Штуки из пачки: хвост меньше полштуки не мешает продать последнюю — касса НЕ ставит allow_negative_stock ради хвоста.</summary>
    public const string PackPiecesTail = "pack_pieces_tail";
    /// <summary>pos/quote/ понимает sale_package_id (целые пачки). Касса целые пачки шлёт обычной строкой — признак только для справки.</summary>
    public const string QuoteSalePackageId = "quote_sale_package_id";
    /// <summary>analytics/pnl/?by=category|brand — прибыль по категориям/брендам, суммы строк = итог отчёта.</summary>
    public const string PnlByCategory = "pnl_by_category";
    /// <summary>2026-12-24 (ответ бэкенда к №19): products/changes/?extra=codes — в строках ленты коды товара (barcode, article, code, plu, alternate_barcodes, packages…).</summary>
    public const string ProductChangesCodes = "product_changes_codes";
    /// <summary>2026-12-24 (ответ бэкенда к №19): products/list/?ids=uuid,… — карточки пачкой до 100. Без признака параметр не слать (старый сервер вернёт весь каталог).</summary>
    public const string ProductsListIds = "products_list_ids";
    /// <summary>2026-12-27 (ответ Умара 26–27.12): признак «18+» товара (<c>is_adult</c>) в products/changes/?extra=codes и в списке товаров (<see cref="NurMarketKassa.Services.AdultProductFlags"/>).</summary>
    public const string ProductChangesAdult = "product_changes_adult";
    /// <summary>2026-12-25 (ответ бэкенда #0019a): сервер понимает настройку магазина settings/stock/ negative_sale_pin — продажа в минус кассиром только по PIN владельца/админа.</summary>
    public const string NegativeSalePin = "negative_sale_pin";

    /// <summary>2026-11-28: как <see cref="Cached"/>, но и на экране входа: после перезапуска компания ещё не загружена, ключ аккаунта в памяти («c:id|») не совпадает с сохранённым («c:id|id»), и список с диска не находился.
    /// Если по точному ключу ответа нет — берётся сохранённый список того же аккаунта (по префиксу ключа). null — списка нет нигде.</summary>
    public static bool? CachedLoose(string name)
    {
        if (Cached(name) is { } known)
            return known;
        try
        {
            var last = UserPreferences.Instance.LastDataAccountKey;
            var path = FilePath;
            if (string.IsNullOrWhiteSpace(last) || !File.Exists(path))
                return null;
            var text = AtomicFile.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return null;
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("accounts", out var accounts) || accounts.ValueKind != JsonValueKind.Object)
                return null;
            var prefix = DiskKey(last + "|");
            foreach (var entry in accounts.EnumerateObject())
            {
                if (!entry.Name.StartsWith(prefix, StringComparison.Ordinal)
                    || entry.Value.ValueKind != JsonValueKind.Object
                    || !entry.Value.TryGetProperty("features", out var list) || list.ValueKind != JsonValueKind.Array)
                    continue;
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Collect(list, set);
                return set.Contains(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
        {
            PosLogger.Log($"Признаки сервера (capabilities): сохранённый список не прочитан ({ex.GetType().Name}).", "WARNING");
        }
        return null;
    }

    /// <summary>2026-11-05: синхронная проверка признака для мест, где ждать сеть нельзя (расчёт «Касса:», тело чека). true — признак есть у ЭТОГО аккаунта; нет списка, он устарел
    /// или запрос не удался — false (поведение «как раньше»). Если список не получен или старше срока, в фоне просит его заново (ServerAddons.Api — тот же клиент, что у бонусов).</summary>
    public static bool Has(string name)
    {
        var known = Cached(name);
        if (!Fresh(out _)) // список ещё не получен, устарел или прошлый запрос не удался (раз в минуту) — в фоне запросить заново; сама проверка не ждёт
            RefreshInBackground(force: false);
        return known == true;
    }

    private static int _bgRunning;

    private static void RefreshInBackground(bool force)
    {
        if (ServerLoyalty.ApiProvider?.Invoke() is not { } api || string.IsNullOrEmpty(api.AccessToken))
            return;
        if (Interlocked.Exchange(ref _bgRunning, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            try { await LoadAsync(api, force: force).ConfigureAwait(false); }
            catch { /* LoadAsync сам пишет в журнал */ }
            finally { Volatile.Write(ref _bgRunning, 0); }
        });
    }

    /// <summary>Загрузить список заранее — после входа и при смене аккаунта (сервер ceba67c отдаёт признаки только с токеном: до входа — 401, пустой список после 401 не считается «признаков нет»,
    /// а повторяется), чтобы Has() сразу знал ответ. Запрос всегда заново, а не из кэша неудачи.</summary>
    public static void WarmUp() => RefreshInBackground(force: true);

    /// <summary>Только для тестов: подставить список признаков для текущего аккаунта.</summary>
    internal static void SetFeaturesForTests(params string[] names)
    {
        _cache = (DateTime.UtcNow, AccountKey(), new HashSet<string>(names, StringComparer.OrdinalIgnoreCase), true, false);
        _diskTriedFor = AccountKey(); // тест ставит список сам — с диска ничего не подмешиваем
    }

    /// <summary>2026-11-30 (задача I): только для тестов — подставить тариф компании (capabilities.plan) для текущего аккаунта; null — «плана нет».</summary>
    internal static void SetPlanForTests(PlanInfo? plan) => _plan = (AccountKey(), plan);

    /// <summary>Только для тестов: сбросить память (файл на диске остаётся) — как перезапуск кассы.</summary>
    internal static void ResetMemoryForTests()
    {
        _cache = null;
        _diskTriedFor = null;
        _lastError = null;
    }

    /// <summary>Только для тестов: папка файла признаков (по умолчанию AppPaths.Local\NurMarketKassa — общая для кассы и программы владельца).</summary>
    internal static string? DirOverride { get; set; }

    /// <summary>Только для тестов: список в памяти — «последний известный» (обновление не удалось или взят с диска).</summary>
    internal static bool IsStaleForTests => _cache is { Stale: true };

    private static bool Fresh(out (DateTime At, string Account, HashSet<string> Features, bool Ok, bool Stale) c)
    {
        TryLoadFromDisk();
        if (_cache is { } cur && cur.Account == AccountKey() && DateTime.UtcNow - cur.At < (cur.Ok && !cur.Stale ? Ttl : FailTtl))
        {
            c = cur;
            return true;
        }
        c = default;
        return false;
    }

    /// <summary>Без запроса: true/false, если список уже получен для ЭТОГО аккаунта; null — ещё не спрашивали или запрос не удался.</summary>
    public static bool? Cached(string name)
    {
        TryLoadFromDisk();
        return _cache is { Ok: true } c && c.Account == AccountKey() ? c.Features.Contains(name) : null;
    }

    // ───────────── 2026-11-06 (аудит №5, Л5-01): последний известный список — на диске, по аккаунту ─────────────

    private static string FilePath => Path.Combine(DirOverride ?? AppPaths.KassaLocal, "server-capabilities.json");

    private static bool HasAccount(string account) => account.Trim('|').Length > 0;

    private static string DiskKey(string account) => AppPaths.ServerKeyPrefix + account;

    /// <summary>Если в памяти списка этого аккаунта нет — берёт последний известный с диска (помечает устаревшим: в фоне всё равно запросится заново). Так сбой при запуске или нет связи
    /// не выключают денежные признаки (weight_line_total_floor, checkout_branch, debt_return_drawer_cash). Ключ записи = сервер (для стенда) + аккаунт и компания.</summary>
    private static void TryLoadFromDisk()
    {
        var account = AccountKey();
        if (_diskTriedFor == account || !HasAccount(account))
            return;
        _diskTriedFor = account;
        if (_cache is { } cur && cur.Account == account && cur.Ok)
            return;
        try
        {
            var path = FilePath;
            if (!File.Exists(path))
                return;
            var text = AtomicFile.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return;
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("accounts", out var accounts) || accounts.ValueKind != JsonValueKind.Object
                || !accounts.TryGetProperty(DiskKey(account), out var entry) || entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("features", out var list) || list.ValueKind != JsonValueKind.Array)
                return;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Collect(list, set);
            _cache = (DateTime.MinValue, account, set, true, true);
            PosLogger.Log($"Признаки сервера (capabilities): взят последний известный список с диска ({set.Count} шт.), обновление запрошено заново.", "INFO");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
        {
            PosLogger.Log($"Признаки сервера (capabilities): файл с последним списком не прочитан ({ex.GetType().Name}).", "WARNING");
        }
    }

    private static void SaveToDisk(string account, HashSet<string> set)
    {
        if (!HasAccount(account))
            return;
        try
        {
            var path = FilePath;
            var accounts = new System.Text.Json.Nodes.JsonObject();
            try
            {
                if (File.Exists(path) && AtomicFile.ReadAllText(path) is { Length: > 0 } old
                    && System.Text.Json.Nodes.JsonNode.Parse(old) is System.Text.Json.Nodes.JsonObject oldRoot
                    && oldRoot["accounts"] is System.Text.Json.Nodes.JsonObject oldAccounts)
                {
                    foreach (var kv in oldAccounts.ToArray()) // не больше 8 записей: новая поверх, лишние старые выбрасываются
                        if (accounts.Count < 7 && kv.Key != DiskKey(account))
                            accounts[kv.Key] = kv.Value?.DeepClone();
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { /* битый файл — перепишем с нуля */ }
            var features = new System.Text.Json.Nodes.JsonArray();
            foreach (var f in set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                features.Add(f);
            accounts[DiskKey(account)] = new System.Text.Json.Nodes.JsonObject { ["saved_at"] = DateTime.UtcNow.ToString("O"), ["features"] = features };
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllText(path, new System.Text.Json.Nodes.JsonObject { ["accounts"] = accounts }.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            PosLogger.Log($"Признаки сервера (capabilities): список не записан на диск ({ex.GetType().Name}).", "WARNING");
        }
    }

    public static async Task<bool> HasAsync(NurMarketApiClient api, string name, CancellationToken ct = default) =>
        (await LoadAsync(api, ct).ConfigureAwait(false)).Contains(name);

    /// <summary>2026-11-01 (контрольный аудит, редактор сайта): как <see cref="LoadAsync"/>, но сбой запроса (таймаут, 5xx, нет сети) возвращается ошибкой,
    /// а не пустым набором: «признака нет» (ответ получен) и «сервер недоступен» экран показывает по-разному. Сбой не выдаётся за «нет возможности»:
    /// при <paramref name="force"/> («Повторить») запрос уходит заново.</summary>
    public static async Task<(IReadOnlySet<string> Features, Exception? Error)> TryLoadAsync(NurMarketApiClient api, CancellationToken ct = default, bool force = false)
    {
        var set = await LoadAsync(api, ct, force).ConfigureAwait(false);
        return (set, _cache is { Ok: false } or { Stale: true } ? _lastError : null);
    }

    public static async Task<IReadOnlySet<string>> LoadAsync(NurMarketApiClient api, CancellationToken ct = default, bool force = false)
    {
        if (!force && Fresh(out var fresh))
            return fresh.Features;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!force && Fresh(out var again))
                return again.Features;
            var account = AccountKey();
            try
            {
                var d = await api.RequestAsync(HttpMethod.Get, "api/main/capabilities/", null, null, ct).ConfigureAwait(false);
                var set = Parse(d);
                Fiscal.FiscalSettings.Apply(d, set, account); // 2026-11-14 (П0-1): блок capabilities.fiscal — режим фискализации компании
                var parsedPlan = PlanInfo.Parse(d);
                _plan = (account, parsedPlan); // 2026-11-20: блок capabilities.plan — тариф (нет плана → null, без падения)
                if (parsedPlan is not null)
                    OfflineAuthSessionStore.NoteServerOfflineMaxDays(parsedPlan.OfflineMaxDays); // 2026-12-19: предел работы без интернета по тарифу
                CompanyModules.NoteCapabilities(d); // 2026-11-21: блок capabilities.modules {profile, version, enabled} — версия изменилась, модули перечитываются
                ClientVersions.NoteCapabilities(d); // 2026-12-17: блок capabilities.client_versions — последняя версия программы («Вышла новая версия»); пока пусто
                // 2026-11-19 (оплата подписки): список признаков изменился (или получен впервые) — меню программы владельца пересчитывает пункты, зависящие от признаков (billing_elqr → «Подписка»).
                var changed = !(_cache is { Ok: true } prev && prev.Account == account && prev.Features.SetEquals(set));
                _cache = (DateTime.UtcNow, account, set, true, false);
                if (changed)
                    try { Changed?.Invoke(); } catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Признаки сервера: обработчик изменения: {ex.Message}", "WARNING"); }
                _lastError = null;
                SaveToDisk(account, set); // 2026-11-06 (Л5-01): ответ получен — это новый «последний известный» список (в том числе пустой: сервер реально ответил без признаков)
                // 2026-11-19 (склад К-5/К-8): признаки политик — в фоне читаем settings/stock/ (только чтение). Без признаков запроса нет.
                // 2026-12-25: и при признаке negative_sale_pin — касса должна знать, требует ли магазин PIN на продажу в минус.
                if (set.Contains(ExpiredSalePolicy) || set.Contains(Reservations) || set.Contains(NegativeSalePin))
                    ServerStock.RefreshPoliciesInBackground();
                // 2026-11-27 (акции v2): набор акций кассы — сразу после признаков (при старте и смене аккаунта), дальше не чаще раза в 5 минут.
                if (set.Contains(PromotionsV2) && !AppMode.IsOwner)
                    PromoV2Store.RefreshInBackground(force: true);
                return set;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Признаки сервера (capabilities) не получены: {ex.Message}", "WARNING");
                _lastError = ex;
                // 2026-11-06 (аудит №5, Л5-01): сбой обновления НЕ заменяет хороший список пустым. Раньше «мигнувший» checkout_branch менял тело оплаты (и ключ повтора),
                // а weight_line_total_floor — правило округления. Держим последний известный список этого аккаунта (память или диск), помечаем устаревшим — повтор через минуту.
                TryLoadFromDisk();
                if (_cache is { Ok: true } good && good.Account == account)
                {
                    _cache = (DateTime.UtcNow, account, good.Features, true, true);
                    return good.Features;
                }

                var empty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _cache = (DateTime.UtcNow, account, empty, false, false);
                return empty;
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Разбор ответа: массив строк, объект «имя → true», вложенные features / capabilities (массив или объект). Пустой результат или чужая форма — WARNING один раз.</summary>
    internal static HashSet<string> Parse(JsonElement d)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recognized = false;
        if (d.ValueKind == JsonValueKind.Array)
        {
            Collect(d, set);
            recognized = true;
        }
        else if (d.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "features", "capabilities" })
                if (d.TryGetProperty(key, out var part) && part.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    Collect(part, set);
                    // 2026-11-19: {"capabilities": {"features": {"offline_accept_late": true}}} — признаки одним уровнем глубже
                    if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("features", out var inner) && inner.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                        Collect(inner, set);
                    recognized = true;
                }
            Collect(d, set); // и признаки прямо в объекте: {"receipt_edit": true}
            // 2026-11-12 (ХМ2, ТЗ хозмаг): флаги компании — {"company_flags": {"hardware_2026_11": true}}; выключенные (false) в список не попадают.
            if (d.TryGetProperty("company_flags", out var flags) && flags.ValueKind == JsonValueKind.Object)
                Collect(flags, set);
            recognized |= set.Count > 0;
        }
        if ((!recognized || set.Count == 0) && !_shapeWarned)
        {
            _shapeWarned = true;
            var raw = d.ValueKind == JsonValueKind.Undefined ? "" : d.GetRawText();
            PosLogger.Log($"Признаки сервера (capabilities): неожиданная форма ответа или пустой список ({d.ValueKind}): {(raw.Length > 300 ? raw[..300] + "…" : raw)}", "WARNING");
        }
        return set;
    }

    private static void Collect(JsonElement part, HashSet<string> set)
    {
        if (part.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in part.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } s)
                    set.Add(s);
        }
        else if (part.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in part.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.True)
                    set.Add(p.Name);
        }
    }
}
