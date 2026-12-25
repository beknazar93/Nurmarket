using System.Text.RegularExpressions;

namespace NurMarketKassa.Services;

/// <summary>2026-11-06: В3 Л4-05 — реестр хранилищ: чьи это файлы в папках данных кассы и владельца.
/// Раньше списки «что принадлежит компании» жили вручную внутри AccountDataIsolation и расходились с реальными файлами (аудит №4, Л4-05).
/// Теперь они здесь, рядом с описанием остальных видов, и проверяются тестом (Tests\Wave3) и скриптом tools/qa/check-store-registry.ps1:
/// файл данных, которого нет в реестре, — ошибка проверки. Новое хранилище = строка в одном из списков ниже.
///
/// Виды (<see cref="StoreKind"/>):
/// <list type="bullet">
/// <item><b>Company</b> — данные компании; при смене компании уносятся в карантин (<c>_previous</c>).</item>
/// <item><b>Terminal</b> — про этот компьютер (сессия, настройки, голосовая модель, WebView, общий справочник); при смене компании остаются.
/// Настройки (user-settings.json) не удаляются, а сбрасываются по списку CompanyScopedSettings.</item>
/// <item><b>SharedByCompanyField</b> — общий файл кассы и владельца, где у каждой записи есть поле «компания»; не уносится целиком (там могут лежать
/// и записи владельца, и записи, нужные при возврате в прежнюю компанию).</item>
/// </list></summary>
public static class CompanyStoreRegistry
{
    /// <summary>Чьё хранилище.</summary>
    public enum StoreKind
    {
        /// <summary>Реестр такого файла не знает — его нужно добавить в один из списков.</summary>
        Unknown,
        Company,
        Terminal,
        SharedByCompanyField,
    }

    /// <summary>Что принадлежит компании, а не этому компьютеру: уносится в карантин при смене компании (папка данных %APPDATA%\NurMarketKassa|NurMarketOwner).
    /// Сессия (auth.dat) уже принадлежит вошедшему и не трогается; модель голоса, WebView2 и общий справочник товаров (global-products.sqlite) — про терминал.
    /// Настройки (user-settings.json) не удаляются, а сбрасываются (CompanyScopedSettings).</summary>
    public static readonly string[] CompanyItems =
    [
        "data",                    // pos_local.db (+ -wal/-shm) и его бэкапы
        "state.json",              // корзины/состояние экрана кассы
        "state.json.bak",          // 2026-10-29: копия прошлой записи (AtomicFile), иначе чужие корзины «воскреснут» при порче
        "cash_history.json",       // внесения и изъятия смены
        "cash_history.json.bak",   // 2026-10-29: то же для истории касс
        "exchange_cash_fix.json",  // 2026-10-06: поправки остатка смены после обмена (ошибка сервера)
        "variant_barcodes.json",   // 2026-10-06: штрихкоды размеров одежды (скан этикетки размера)
        "sale_sizes_cache.json",   // 2026-10-06: запомненные строки чеков для отчёта «Размеры и цвета»
        "deferred_carts.json",     // отложенные чеки
        "offline_pos_state.json",  // очередь непроведённых продаж
        "offline_sales_pending.json",  // старый формат той же очереди: база импортирует его
        "product_thumbs",          // миниатюры товаров
        "BankQr",                  // QR банка — по нему покупатель платит именно этому магазину
        "label-template.json",     // шаблон этикетки
        "ai-chats.json",           // 2026-10-05: прошлые разговоры с ИИ-советником (данные магазина)
        // 2026-10-29: остальное, что лежит в папке данных и принадлежит компании (список по содержимому живой папки кассы).
        "debt-reminders.json", "debt-reminders.json.bak",     // напоминания о долге: расписание, исключённые клиенты, журнал
        "background-receipts",                                // приходы в фоне
        "receiving-draft",                                    // 2026-11-11 (О-5): черновик неоконченной приёмки («Склад → Приёмка», «Закупки → Приём товара») — товары и поставщики компании
        "pending-stock-ops.json",                             // 2026-11-14 (Л-6): списания и перемещения без связи (StockOpsQueue) — склад прежней компании
        "pending-products.json",                              // 2026-11-06: очередь создания новых товаров, заведённых без интернета (PendingProductQueue) — товары прежней компании
        "advisor-morning.json", "cash_articles.json", "catalog_feed_cursor.json", "custom-themes.json",
        // 2026-11-06: В3 Л4-03 — "debt-payments" УБРАНО отсюда: журнал неподтверждённых оплат долга общий для кассы и программы владельца, у каждой записи есть
        // компания (см. SharedByCompanyItems). Раньше касса уносила папку целиком — вместе с записями и замком владельца (замок мог не дать сменить компанию,
        // а унесённая запись «исход неизвестен» после возврата в ту компанию не защищала от второго списания).
        "pending_debt_prepayments.json", "promotion_rules.json",
        "promotions-v2.json", "promo-products.json",             // 2026-11-27: акции v2 (набор для кассы, справочники) и категория/бренд/закупка товаров — данные компании
        "purchases", "revision", "supplier-debts",
        "rental-receipts.json", "upsell-sync.json", "client-docs", "funnel.json", "label-scales.json", "receiving-markup.json",
        "shelf-tag-prices.json", "shelf-tag-prices.json.bak",  // 2026-12-03: с какими ценами напечатаны ценники на полки (товары компании)
        "shtrikhpc-pictures.json",                             // 2026-11-06: что уже записано в папки весов РС-200 (картинки товаров компании)
        "scale-config-backups",                                // 2026-11-06: копии Config.txt весов РС-200 перед записью настроек (ShtrikhPcConfigBackup) — настройки весов этой компании
        "salary_payouts.json", "startup-costs", "error-reports.json", "price-tag-template.json", "price-tag-template.migrated", "bonus-branch-rule.json",
        "error-digest.json",       // 2026-12-17: суточная сводка ошибок для техподдержки (ErrorDigest) — лежит рядом с очередью error-reports.json и относится к компании; при смене компании уходит в карантин
        "profit-pay", "barcode-print-settings.json", "phone-print-settings.json", "menu-badges-seen.txt",
        "backups",                                            // копии общих настроек компании (settings-migration)
        // 2026-10-29: возврат / оплата долга без связи и кэш клиентов для «в долг» — данные компании; неотправленные операции учтены в UnsentSummary.
        "offline_operations.json", "offline_clients.json",
        // 2026-10-31: кэш платных функций, включённых компании на сервере (ServerAddons), — принадлежит компании.
        "server-addons.json", "server-addons.json.bak",
        // 2026-11-13: память прежних PLU весовых товаров (ScalePluHistory: архив освобождает PLU, возврат даёт новый) — товары компании.
        "scale-plu-history.json", "scale-plu-history.json.bak",
        // 2026-11-13: курсор общей ленты событий компании (CompanyEventsFeed) — по компании и филиалу.
        "company-events-cursor.json", "company-events-cursor.json.bak",
        // 2026-11-06 («темы с сайта»): кэш каталога тем/видов кассы с сервера и запись о поставленных с сайта темах (сама тема — в custom-themes.json) — принадлежат компании: покупка привязана к ней.
        "marketplace-themes.json", "marketplace-themes.json.bak", "server-themes.json", "server-themes.json.bak",
        // 2026-11-03: память поиска фото пачками (какие товары компании уже проверены) — принадлежит компании.
        "photo-search-progress.json", "photo-search-progress.json.bak",
        // 2026-11-03 (аудит №3, Т3-04): кэш списка архивных товаров (10 минут) — принадлежит компании.
        "archive-products-cache.json",
        // 2026-11-13 (сервер sn1311): track_serials и warranty_months товаров компании (ProductSerialRules).
        "product-serials.json", "product-serials.json.bak",
        // 2026-11-13 (ответ Умара, строймаркет): sale_units товаров компании (ProductSaleUnits) и последние цены уровней цен для офлайна (PriceLevelCache) — данные компании.
        "product-sale-units.json", "product-sale-units.json.bak", "price-levels-cache.json", "price-levels-cache.json.bak",
        // 2026-11-05 (аудит №4, Л4-05): хранилища, которых не было в списке; три первых — «неотправленное» (см. ProbeUnsent).
        "pending_unknown_checkout.json", "loyalty-queue.json", "loyalty-queue.json.bak", "server_prices.json",
        "telegram-inquiries.json", "telegram-inquiries.json.bak", "telegram-customers.json", "telegram-customers.json.bak", "telegram-owner.json",
        // 2026-11-05 (ревью волн 0–3, п. 6): хранилища волн 2-А/2-Б (список по Grep AppPaths в новых файлах) — иначе новая компания видела бы чужие данные.
        "exchange_cash_fix.archived.json",                    // 2026-11-06 (Л5-03): архив старых поправок «Касса:» (ExchangeCashCorrections) — данные компании
        "cycle-count.json",                                   // «Пересчёт дня»: порог PIN и история «когда считали товар» (товары прежней компании)
        "bank-rules.json",                                    // правила сверки банковской выписки (поставщики, названия платежей)
        "imported",                                           // копии файлов, выбранных в «Импорте» (QR банка, фон, реклама), — настройки с путями сбрасываются
        "suppliers-cache.json", "suppliers-cache.json.bak",   // 2026-11-06 (Б-5): память списка поставщиков (PurchaseReceivingService) — поставщики прежней компании не должны показаться новой
        "suppliers-snapshot.json", "suppliers-snapshot.json.bak", // 2026-11-28: сохранённая копия поставщиков с реквизитами и долгами для работы без связи (SuppliersSnapshotStore) — данные компании
        "telegram-reminders.json", "telegram-chat-lang.json", // напоминания и язык чатов бота прежней компании
        // старое место общих файлов (до переноса в %LOCALAPPDATA%): если остались после обновления, тоже уносим
        "shop-alerts-state.json", "shop-automation.json",
        // 2026-11-26 (отчёт «Проверка сфер», Д2): хранилища сфер и приёмки, которых не было в реестре (check-store-registry.ps1) — данные компании, иначе новая компания на этом ПК увидит чужие.
        "autopart-meta.json",                                 // «Автозапчасти»: ячейка, аналоги, атрибуты товаров (PartMetaStore)
        "pharmacy-meta.json",                                 // 2026-12-17 «Аптека»: МНН, форма, дозировка, «по рецепту» товаров (PharmacyMetaStore)
        "volume-prices.json", "currency-rates.json",          // «Базар»: цены за объём и курсы валют (BazaarVolumePrices, BazaarCurrencies)
        "receiving-pack-sizes.json",                          // память фасовки при приёмке (ReceivingPacks) — товары компании
        "receiving-carcass-yield.json",                       // «Выход мяса» (CarcassYield) — товары и закупка компании
        "phone-print-journal.json",                           // журнал печати чеков с телефона (PhoneSalePrintJournal) — продажи компании
        "product-merge",                                      // журнал объединения товаров (MergeStore) — товары компании
        "Rongta",                                             // рабочий products.txp для весов Rongta — товары компании
        // 2026-11-27 (check-store-registry, хранилища 1.17.96): сохранённые входы кассиров по QR-бейджу (CashierBadgeVault, секрет — токены кассиров компании)
        // не должны достаться другой компании на этом ПК; рассылка клиентам (ClientMailing: клиенты, «не беспокоить») и выбор частей/формата выгрузки в 1С (OneCExport).
        "cashier_badge_sessions.dat", "cashier_badge_sessions.dat.bak", "client-mailing.json", "onec-export.json",
        // 2026-12-03: колокольчик программы владельца (StockNotificationCenter) — отметки «прочитано» и копия сроков годности товаров компании.
        "owner-notifications.json", "owner-notifications.json.bak",
        // 2026-12-05: память имён сотрудников по служебным номерам (StaffNames) — сотрудники компании.
        "staff-names.json", "staff-names.json.bak",
    ];

    /// <summary>Шаблоны имён в папке данных (флаги «бонусы импортированы» по компаниям, резервные копии настроек с ключами).</summary>
    public static readonly string[] CompanyPatterns = ["meat-sets.*.json", "meat-settings.*.json", /* 2026-12-20: «Мясной отдел» — наборы и настройки по компании */ "loyalty-imported-*.flag", "user-settings.json.bak*", "telegram-updates-*.json", "bulk-journal-*.json",
        "label-scales.before-owner-copy-*.json", // 2026-12-04: запасной список весов кассы перед копией из программы владельца
        // 2026-11-06 (аудит №5, Л5-03): запасные файлы отложенной записи (AtomicFile) — иначе при следующем запуске RecoverPending вернёт состояние прежней компании на место рабочего файла.
        "*.pending", "*.pending.old"];

    /// <summary>Журналы компании в %LOCALAPPDATA%\NurMarketKassa (возвраты, списания «в минус», удаления из чека).</summary>
    public static readonly string[] CompanyLocalItems =
    [
        "coupon-uses.json", "coupon-uses.json.bak", "coupon-applied.json", "coupon-applied.json.bak", "coupon-template.json", "coupon-template.json.bak", "coupon-codes.dat", // 2026-12-10: счётчик применений скидочных купонов, вид купона для печати и зашифрованные коды выданных купонов (этот ПК) — данные компании
        "loss-sales.json", "sale-returns.json", "sale-returns.json.bak", "cart-removals.jsonl",
        "serial-journal.json", "serial-journal.json.bak", "electronics-settings.json", "electronics-settings.json.bak", // 2026-11-13 (сфера «Электроника»): местный журнал серийников и настройки категорий/гарантии — данные компании
        "pending-money-keys.json",                           // 2026-11-06: В2 Л5-14 — ключи повтора денежных POST без ответа (PendingMoneyKeys): ключ прежней компании не должен лечь на операцию новой
        // 2026-11-05 (ревью волн 0–3, п. 6): общие файлы кассы и владельца волн 2-А/2-Б (антифрод, привязки Telegram к чекам, оповещения и автоматика магазина, уведомления об аренде).
        "antifraud-settings.json", "fraud-events.jsonl", "fraud-notified.json", "telegram-receipt-links.json",
        "shop-alerts-state.json", "shop-automation.json", "rental-alerts.json",
        // 2026-11-06 (аудит №5, Л5-11): порог PIN ревизии и история пересчётов теперь общий файл кассы и владельца (история — товары прежней компании).
        "cycle-count.json", "cycle-count.json.bak",
        "timesheet-marks.json", "timesheet-marks.json.bak",   // 2026-11-08: отметки сотрудников в табеле (TimesheetMarksService) — общий файл кассы и владельца, данные компании
        "fiscal-queue.json", "fiscal-queue.json.bak", "fiscal-settings.json", "fiscal-settings.json.bak", // 2026-11-14 (П0-1): очередь фискальных чеков и последний известный режим фискализации (FiscalQueueStore, FiscalSettings) — данные компании
        "repair-orders.json", "repair-orders.json.bak",       // 2026-11-13: квитанции «Ремонта и сервиса» (RepairOrderStore) — данные компании, общий файл кассы и владельца
        "trade-in-records.json", "trade-in-records.json.bak", // 2026-11-13: выкупы «Trade-in / скупки» (TradeInStore) — данные компании (паспорт и телефоны клиентов)
        "parts-orders.json", "parts-orders.json.bak", "parts-orders.json.bad", "autoparts-products.json", "autoparts-products.json.bak", // 2026-11-20: «Заказ под клиента» и признаки товаров «Автозапчастей» — данные компании
        "estimates.json", "estimates.json.bak",               // 2026-11-19: сметы «Сметы» (EstimateStore) — данные компании (клиенты, цены), общий файл кассы и владельца
        "badge_attempts.json",                                // 2026-11-27: неудачные попытки входа по QR-бейджу (CashierBadgeThrottle, %LOCALAPPDATA%) — данные компании
        "removed-products.json", "removed-products.json.bak", // 2026-11-06: память об удалённых/архивных товарах (закупка, категория, бренд для прошлых периодов аналитики) — товары прежней компании
    ];

    /// <summary>2026-11-06: В3 Л4-05 — общие файлы кассы и владельца с полем «компания» у каждой записи: при смене компании не уносятся целиком.
    /// Папка debt-payments: журнал неподтверждённых оплат долга + межпроцессный замок (ключ записи — компания|клиент).
    /// pending_shift_closes.json: очередь закрытий смен; чужую смену SyncService не трогает (сверяет CompanyId).</summary>
    // 2026-12-23 (вопрос бэкенда №19): code-backfill-tried.json — «карточку без кодов уже читали», внутри по ключу компании.
    // 2026-12-24 (аудит №8, check-store-registry): ключи повтора (Idempotency-Key, 7 суток) операций без ответа сервера — у каждой записи своя компания
    // (pending_carcass_closes: ключ слота «компания|туша»; pending_carcass_creates и pending_stock_acts: поле CompanyId; pending_supplier_returns: подпись с id поставщика компании).
    // Целиком не уносятся: при возврате в прежнюю компанию тот же повтор должен уйти тем же ключом (иначе двойное списание / двойной возврат).
    public static readonly string[] SharedByCompanyItems = ["debt-payments", "pending_shift_closes.json", "pending_shift_closes.json.bak", "code-backfill-tried.json",
        "pending_carcass_closes.json", "pending_carcass_creates.json", "pending_stock_acts.json", "pending_supplier_returns.json"];

    /// <summary>2026-11-06: В3 Л4-05 — всё, что в папке данных относится к компьютеру и при смене компании остаётся.</summary>
    public static readonly string[] TerminalItems =
    [
        "auth.dat", "auth.dat.bak",                                  // вошедший пользователь (сессия)
        "user-settings.json", "user-settings.json.before-restore", // настройки терминала (компанийные поля сбрасываются отдельно; копии user-settings.json.bak* уносятся — см. CompanyPatterns)
        "VoiceModel", "WebView2", "global-products.sqlite",          // модель голоса, профиль WebView2, общий справочник товаров
        "accounts", "local_accounts",                                // прежний каталог accounts\{ключ} и автономные аккаунты этого ПК
        "Logs", "device-key.txt", "owner-shortcut.created", "owner-shortcut.state", "install-choice.pending", // 2026-12-04: ярлык программы владельца — про этот ПК
         "server-capabilities.json", "server-capabilities.json.bak", // %LOCALAPPDATA%\NurMarketKassa
        "stock-policies.json", "stock-policies.json.bak",           // 2026-12-25 (аудит кассы №17, п. 1): последние настройки settings/stock/ — внутри по ключу «сервер + аккаунт|компания», как server-capabilities.json
        // 2026-11-26 (Д2): служебные файлы этого компьютера, которых не было в реестре: вид окна приёмки, офлайн-вход, журнал обращений в поддержку, отчёты о сбоях.
        "receiving-view.json", "offline_auth_session.dat", "offline_auth_session.json", "support-requests.json", "CrashReports", "perf-summary-day.txt", "android-no-nested-loop",
        "phone-scan-buffer.lock",                                    // 2026-12-04: замок переноса накопителя сканов (касса и владелец) — пустой файл этого ПК
        "scale-last-good.txt",                                       // 2026-12-24 (аудит №8): последний рабочий адрес весов (ScaleLinkDiagnostics) — сеть этого ПК
        "module-trust",                                              // 2026-12-24 (аудит кассы №11, п. 4): копия доверия к ключам модулей (ModuleKeyTrust) — про программу на этом ПК
        PreviousFolderName,                                          // сам карантин
    ];

    /// <summary>Папка карантина внутри папки данных (то же имя, что у AccountDataIsolation.PreviousFolderName).</summary>
    public const string PreviousFolderName = "_previous";

    private static readonly string[] Tails = [".bak", ".pending", ".pending.old", ".tmp"];

    /// <summary>Вид хранилища по имени файла или папки (без пути). Учитывает хвосты <c>.bak</c>, <c>.pending</c>, <c>.pending.old</c>, <c>.tmp</c>.</summary>
    public static StoreKind Classify(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return StoreKind.Unknown;
        var fileName = Path.GetFileName(name.Trim().TrimEnd('\\', '/'));
        foreach (var candidate in WithoutTails(fileName))
        {
            if (Has(CompanyItems, candidate) || CompanyPatterns.Any(p => Matches(p, candidate)))
                return StoreKind.Company;
            if (Has(CompanyLocalItems, candidate))
                return StoreKind.Company;
            if (Has(SharedByCompanyItems, candidate))
                return StoreKind.SharedByCompanyField;
            if (Has(TerminalItems, candidate))
                return StoreKind.Terminal;
        }
        return StoreKind.Unknown;
    }

    private static IEnumerable<string> WithoutTails(string fileName)
    {
        yield return fileName;
        foreach (var tail in Tails)
            if (fileName.EndsWith(tail, StringComparison.OrdinalIgnoreCase) && fileName.Length > tail.Length)
                yield return fileName[..^tail.Length];
    }

    private static bool Has(string[] list, string name) => list.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static bool Matches(string pattern, string name)
    {
        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$";
        return Regex.IsMatch(name, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
