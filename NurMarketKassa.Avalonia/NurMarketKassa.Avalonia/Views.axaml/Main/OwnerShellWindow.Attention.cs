using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-18, редизайн сводки (этап О1, макет design/NurMarket-design «Owner»): блок «Требует внимания» справа от
/// графика. Собирает то, что программа владельца уже знает, без новых запросов к серверу: сроки проката (RentalDueNotifier,
/// раньше — только карточка в меню), долги клиентов (карточка «Долги», OwnerShellWindow.Debts.cs), новые заказы с сайта
/// (число у пункта меню) и товары на исходе (каталог в памяти, ApplyLowStock). Строка: точка (красная — просрочено / нет
/// в наличии, оранжевая — ждёт), заголовок, серое пояснение и действие справа — переход тем же пунктом меню, что слева.
/// Здесь же — «Спросить Нур Советника» в шапке сводки.</summary>
public partial class OwnerShellWindow
{
    private sealed record AttentionStock(string Name, double Quantity, string? Unit);

    /// <param name="Approx">2026-10-18, ревью после живой проверки: сумма не точная (быстрый список или «уточняется») — «≈».</param>
    /// <param name="Note">Пояснение к «≈» (общий текст карточки «Долги»).</param>
    private sealed record AttentionDebts(decimal Total, int Count, decimal Old, bool Approx = false, string? Note = null); // 2026-12-23 (аудит владельца №8): деньги долгов — decimal

    /// <summary>Сколько товаров на исходе показать строками (остальные — «Ещё товаров на исходе: N»).</summary>
    private const int AttentionStockRows = 3;

    private readonly List<AttentionStock> _attnStock = new();
    private int _attnStockMore;
    private AttentionDebts? _attnDebts;
    /// <summary>2026-12-16 (аудит 16.12, дыра 5): сколько товаров с ценой продажи ниже закупки (считает ApplyLowStock по каталогу в памяти).</summary>
    private int _attnBelowCost;
    // 2026-12-11 (раунд 4): потерянные пересчёты кассира — читаются в фоне из базы кассы этого ПК (SiblingTillQueue), не на UI-потоке.
    private (int Count, DateTime LastAt, double LastAmount) _attnRecountLost;

    // 2026-10-18, ревью О1: «Всё в порядке — срочных дел нет» показывался, когда данные просто ещё не загрузились (конструктор,
    // офлайн, ошибка долгов). Теперь — «Загрузка…», пока хоть один источник не получен, «Всё в порядке» — когда все получены и пусты.
    private bool _attnStockLoaded;
    private bool _attnDebtsLoaded;
    /// <summary>2026-10-18, девятый круг (п.8): долги не загрузились — строка «Не удалось загрузить долги» с кнопкой «Повторить».</summary>
    private bool _attnDebtsFailed;
    private readonly DateTime _attnCreatedUtc = DateTime.UtcNow;

    // 2026-11-06 (Б-4): неотправленное — число из фонового чтения (RefreshUnsentAsync): свои очереди через OutboxService и очередь кассы этого ПК.
    private int _attnUnsent;
    private int _attnUnsentTill;
    /// <summary>2026-12-24 (аудит владельца №11, п. 8): открытые некорректные чеки — тоже из фонового чтения (RefreshUnsentAsync), а не SQLite в каждом RenderAttention.</summary>
    private int _attnIrregular;
    private bool _attnUnsentHooked;
    private int _attnUnsentBusy;
    private bool _attnUnsentAgain;

    /// <summary>Подписка на «очередь изменилась» + опрос раз в 20 с (очередь кассы лежит в другой папке — событий от неё нет). Включается при первом показе блока.</summary>
    private void HookUnsentWatch()
    {
        if (_attnUnsentHooked)
            return;
        _attnUnsentHooked = true;
        void OnOutboxChanged() => Dispatcher.UIThread.Post(() => _ = RefreshUnsentAsync());
        OutboxSetup.EnsureRegistered();
        OutboxService.Default.Changed += OnOutboxChanged;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += (_, _) =>
        {
            _ = RefreshUnsentAsync();
            // Пока блок пуст и данные сервера не пришли, подпись зависит от времени (см. конец RenderAttention) — перерисовать.
            if (AttentionEmptyText.IsVisible)
                RenderAttention();
        };
        timer.Start();
        Closed += (_, _) =>
        {
            timer.Stop();
            OutboxService.Default.Changed -= OnOutboxChanged;
        };
        _ = RefreshUnsentAsync();
    }

    /// <summary>2026-11-06 (Б-8): подпись «Сводки», когда сессия потеряна (сервер отвечает 401).</summary>
    internal static string ExpiredHeaderText() => SessionExpiryMonitor.SummaryHeaderText ?? "";

    private async Task RefreshUnsentAsync()
    {
        if (_loggingOut)
            return;
        if (Interlocked.Exchange(ref _attnUnsentBusy, 1) != 0)
        {
            _attnUnsentAgain = true;
            return;
        }
        try
        {
            do
            {
                _attnUnsentAgain = false;
                var access = OutboxSetup.CurrentAccess(); // роль берётся на UI-потоке
                var (own, till, lost, irregular) = await Task.Run(() => (OutboxService.Default.Snapshot(access).Count, SiblingTillQueue.CountUnsent(), SiblingTillQueue.ClosingRecountLostRecent(),
                    IrregularReceiptsStore.LoadAll().Count(e => e.ClosedAt is null))).ConfigureAwait(true);
                if (_loggingOut)
                    return;
                if (own != _attnUnsent || till != _attnUnsentTill || lost != _attnRecountLost || irregular != _attnIrregular)
                {
                    _attnUnsent = own;
                    _attnUnsentTill = till;
                    _attnRecountLost = lost;
                    _attnIrregular = irregular;
                    RenderAttention();
                }
            }
            while (_attnUnsentAgain);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Сводка: «Требует внимания» — неотправленное не прочитано ({ex.Message}).", "WARNING");
        }
        finally
        {
            Interlocked.Exchange(ref _attnUnsentBusy, 0);
        }
    }

    /// <summary>Сроки проката известны: сфера без проката, проверка прошла — или прошло 3 минуты (RentalDueNotifier
    /// на 403/404 молча перестаёт спрашивать, первый раз — через 20 с после запуска).</summary>
    private bool AttentionRentalsLoaded =>
        !MarketSpheres.HasRentals // 2026-10-20: прокат во всех сферах
        || RentalDueNotifier.Last is not null
        || DateTime.UtcNow - _attnCreatedUtc > TimeSpan.FromMinutes(3);

    /// <summary>2026-10-20: подписка на «каталог в памяти обновлён» сделана (см. RenderAttention).</summary>
    private bool _attnCatalogHooked;

    /// <summary>2026-10-20, аудит программы владельца: при первом показе «Требует внимания» был неполным — каталог
    /// догружался позже, и «Нет в наличии» / «на исходе» появлялись только после смены периода. Теперь блок
    /// пересчитывается, когда каталог в памяти обновился (CatalogCacheService.CacheUpdated, приходит на UI-потоке).</summary>
    private void OnAttentionCatalogUpdated()
    {
        if (_loggingOut)
            return;
        ApplyLowStockInBackground(); // 2026-12-23 (аудит владельца №7, оптимизация): обход каталога — в фоне, пачка событий — один пересчёт
    }

    /// <summary>2026-12-06 (живая проверка): при «тёплом старте» каталог попадает в память без события CacheUpdated — «Заканчивается» и «Нет в наличии» стояли
    /// прочерком до смены периода (или 15 минут). Пока каталог пуст — раз в 2 с проверяем, не появился ли (не дольше 10 минут).</summary>
    private void WaitForAttentionCatalog()
    {
        if (CatalogCacheService.Products.Count > 0)
            return;
        var left = 300;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            var loaded = CatalogCacheService.Products.Count > 0;
            if (!loaded && !_loggingOut && --left > 0)
                return;
            timer.Stop();
            if (loaded && !_loggingOut)
                ApplyLowStock();
        };
        Closed += (_, _) => timer.Stop();
        timer.Start();
    }

    private void RenderAttention()
    {
        if (AttentionList is null)
            return;
        if (!_attnCatalogHooked)
        {
            _attnCatalogHooked = true;
            CatalogCacheService.CacheUpdated += OnAttentionCatalogUpdated;
            Closed += (_, _) => CatalogCacheService.CacheUpdated -= OnAttentionCatalogUpdated;
            WaitForAttentionCatalog(); // 2026-12-06
        }
        HookUnsentWatch(); // 2026-11-06 (Б-4)
        AttentionList.Children.Clear();
        var urgent = new List<Control>();
        var waiting = new List<Control>();

        // 2026-11-19 (оплата подписки): за 7/3/1 день до конца подписки — «Подписка заканчивается через N дн.» с «Продлить» (ведёт в «Подписку», если она доступна: признак billing_elqr).
        // Дата — из профиля компании (без запроса к серверу); просрочена — «Подписка истекла» красным. Без пункта «Подписка» строка без действия.
        try
        {
            if (CompanyInfoService.GetCachedSubscriptionStatus() is { } sub)
            {
                var step = BillingAccess.ReminderStep(sub.EndDate, DateTimeOffset.Now);
                var remind = BillingAccess.ReminderText(sub.EndDate, DateTimeOffset.Now);
                var day = BillingAccess.Day(sub.EndDate);
                // 2026-12-17 (жалоба владельца): нажатие на всю строку сразу открывает оплату тарифа (SubscriptionPayment: владельцу/админу — окно оплаты, иначе подсказка); кнопка «Оплатить ›» — тот же путь.
                if (step is int s && s != 0 && remind is not null)
                    (s <= 3 ? urgent : waiting).Add(AttentionRow(s <= 3, remind,
                        Tr.T($"Подписка до {day}", $"Жазылуу {day} чейин", $"Subscription until {day}", $"Abonelik bitişi: {day}", $"Obuna {day} gacha"),
                        BillingAccess.PayActionText(), "subscription",
                        SubscriptionPayment.Route() == SubscriptionPayRoute.None ? null : () => SubscriptionPayment.Open(this)));
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сводка: «Требует внимания» — срок подписки не прочитан ({ex.Message}).", "WARNING");
        }

        // Прокат — те же условия, что у значка «Проката» и плашки проката (UpdateRentalAlert; 2026-10-18, О2 — плашка над разделом, не в меню).
        if (RentalDueNotifier.Last is { Count: > 0 } rentals && MarketSpheres.HasRentals) // 2026-10-20: во всех сферах
        {
            var action = Tr.T("Прокат", "Прокат", "Rentals", "Kiralama", "Prokat");
            if (rentals.Overdue.Count > 0)
                urgent.Add(AttentionRow(true,
                    Tr.T($"Прокат: просрочено {rentals.Overdue.Count}", $"Прокат: мөөнөтү өттү {rentals.Overdue.Count}", $"Rentals: {rentals.Overdue.Count} overdue",
                        $"Kiralama: {rentals.Overdue.Count} gecikmiş", $"Prokat: muddati o'tgan {rentals.Overdue.Count}"),
                    RentalLine(rentals.Overdue), action, "rentals"));
            if (rentals.Today.Count > 0)
                waiting.Add(AttentionRow(false,
                    Tr.T($"Прокат: вернуть сегодня {rentals.Today.Count}", $"Прокат: бүгүн кайтаруу {rentals.Today.Count}", $"Rentals: {rentals.Today.Count} due today",
                        $"Kiralama: bugün iade {rentals.Today.Count}", $"Prokat: bugun qaytarish {rentals.Today.Count}"),
                    RentalLine(rentals.Today), action, "rentals"));
            if (rentals.Tomorrow.Count > 0)
                waiting.Add(AttentionRow(false,
                    Tr.T($"Прокат: вернуть завтра {rentals.Tomorrow.Count}", $"Прокат: эртең кайтаруу {rentals.Tomorrow.Count}", $"Rentals: {rentals.Tomorrow.Count} due tomorrow",
                        $"Kiralama: yarın iade {rentals.Tomorrow.Count}", $"Prokat: ertaga qaytarish {rentals.Tomorrow.Count}"),
                    RentalLine(rentals.Tomorrow), action, "rentals"));
        }

        // Новые заказы с сайта — число, что у пункта меню (опрос PollSiteOrdersAsync, только если список заказов включён).
        if (_siteOrdersNewCount > 0 && _navButtons.ContainsKey("siteorders"))
            waiting.Add(AttentionRow(false,
                Tr.T($"Новые заказы с сайта: {_siteOrdersNewCount}", $"Сайттан жаңы заказдар: {_siteOrdersNewCount}", $"New website orders: {_siteOrdersNewCount}",
                    $"Yeni web sitesi siparişleri: {_siteOrdersNewCount}", $"Saytdan yangi buyurtmalar: {_siteOrdersNewCount}"),
                Tr.T("Ждут обработки", "Иштетүүнү күтүп жатат", "Waiting to be processed", "İşlenmeyi bekliyor", "Ishlov berilishini kutmoqda"),
                Tr.T("Заказы", "Заказдар", "Orders", "Siparişler", "Buyurtmalar"), "siteorders"));

        // 2026-10-19, вторая живая проверка: строка долгов — на постоянном месте (сразу после просроченного проката, до товаров).
        // Раньше она шла в «ждущие» после всех «Нет в наличии», и когда остатки догружались позже, переезжала с 1-го места вниз.
        if (_attnDebtsFailed)
            urgent.Add(AttentionRetryRow(
                Tr.T("Не удалось загрузить долги", "Карыздарды жүктөө мүмкүн болгон жок", "Couldn't load debts", "Borçlar yüklenemedi", "Qarzlarni yuklab bo'lmadi"),
                Tr.T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish"),
                () => _ = RefreshDebtsCardAsync(force: true)));
        else if (_attnDebts is { } debts)
        {
            var sub = Tr.T($"Должников: {debts.Count}", $"Карыздарлар: {debts.Count}", $"Debtors: {debts.Count}", $"Borçlu: {debts.Count}", $"Qarzdorlar: {debts.Count}")
                      + (debts.Note is { } note ? "\n" + note : "");
            if (debts.Old > 0.005m)
                sub += "\n" + Tr.T($"Больше 30 дней: {Money(debts.Old)}", $"30 күндөн ашык: {Money(debts.Old)}", $"Over 30 days: {Money(debts.Old)}",
                    $"30 günden fazla: {Money(debts.Old)}", $"30 kundan ortiq: {Money(debts.Old)}");
            urgent.Add(AttentionRow(false,
                Tr.T($"Долги клиентов: {(debts.Approx ? "≈ " : "")}{Money(debts.Total)}", $"Кардарлардын карыздары: {(debts.Approx ? "≈ " : "")}{Money(debts.Total)}",
                    $"Customer debts: {(debts.Approx ? "≈ " : "")}{Money(debts.Total)}", $"Müşteri borçları: {(debts.Approx ? "≈ " : "")}{Money(debts.Total)}",
                    $"Mijozlar qarzlari: {(debts.Approx ? "≈ " : "")}{Money(debts.Total)}"),
                sub, Tr.T("Долги", "Карыздар", "Debts", "Borçlar", "Qarzlar"), "debts"));
        }

        // 2026-11-02 (аудит №2, В-16): ещё два пункта из уже существующих хранилищ этого компьютера — неотправленное на сервер и открытые
        // «некорректные чеки». Без перехода: некорректные чеки разбираются в кассе (Меню → «Некорректные чеки»).
        // 2026-11-06 (Б-4): «Не отправлено» считает ВСЁ неотправленное (OutboxService: чеки, возвраты, приходы в фоне, новые товары, смены, операции
        // этой программы) и очередь кассы на этом же компьютере (SiblingTillQueue). Число приходит из фонового чтения (RefreshUnsentAsync) — UI не ждёт базу.
        try
        {
            var unsent = _attnUnsent + _attnUnsentTill;
            if (unsent > 0)
                urgent.Add(AttentionRow(false,
                    Tr.T($"Не отправлено на сервер: {unsent}", $"Серверге жөнөтүлгөн жок: {unsent}", $"Not sent to the server: {unsent}",
                        $"Sunucuya gönderilmedi: {unsent}", $"Serverga yuborilmadi: {unsent}"),
                    Tr.T("Чеки, приходы, новые товары и операции, сделанные без связи, ждут отправки.",
                        "Байланышсыз жасалган чектер, кирүүлөр, жаңы товарлар жана операциялар жөнөтүлүүнү күтүп жатат.",
                        "Receipts, receivings, new products and operations made offline are waiting to be sent.",
                        "Bağlantısız yapılan fişler, mal kabulleri, yeni ürünler ve işlemler gönderilmeyi bekliyor.",
                        "Aloqasiz qilingan cheklar, kirimlar, yangi mahsulotlar va amallar yuborilishini kutmoqda.")
                    + (_attnUnsentTill > 0
                        ? "\n" + Tr.T($"Из них в кассе этого компьютера: {_attnUnsentTill}", $"Анын ичинде ушул компьютердин кассасында: {_attnUnsentTill}",
                            $"Of them in this computer's till: {_attnUnsentTill}", $"Bunlardan bu bilgisayarın kasasında: {_attnUnsentTill}", $"Shundan shu kompyuter kassasida: {_attnUnsentTill}")
                        : ""),
                    Tr.T("Открыть", "Ачуу", "Open", "Aç", "Ochish"), "outbox")); // 2026-11-06: строка ведёт в «Неотправленное»
            // 2026-12-11 (повторный аудит, P2): сервер сам закрыл смену, а пересчёт кассира на него не попал (журнал этого ПК, 14 суток) — владелец должен сверить ящик.
            var lostRecount = _attnRecountLost;
            if (lostRecount.Count > 0)
            {
                var lostCash = Money(lostRecount.LastAmount);
                var lostDay = lostRecount.LastAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
                urgent.Add(AttentionRow(false,
                    Tr.T($"Пересчёт кассира не дошёл до сервера: {lostRecount.Count}", $"Кассирдин эсеби серверге жеткен жок: {lostRecount.Count}", $"Cashier's count did not reach the server: {lostRecount.Count}",
                        $"Kasiyerin sayımı sunucuya ulaşmadı: {lostRecount.Count}", $"Kassir hisobi serverga yetmadi: {lostRecount.Count}"),
                    Tr.T($"Смену закрыл сервер сам. Последний случай: {lostDay}, пересчёт {lostCash} — сверьте с ящиком.",
                        $"Сменаны сервер өзү жапты. Акыркы учур: {lostDay}, эсеп {lostCash} — кассадагы акча менен салыштырыңыз.",
                        $"The server closed the shift itself. Latest case: {lostDay}, count {lostCash} — check it against the drawer.",
                        $"Vardiyayı sunucu kendisi kapattı. Son olay: {lostDay}, sayım {lostCash} — çekmeceyle karşılaştırın.",
                        $"Smenani server o'zi yopdi. Oxirgi holat: {lostDay}, hisob {lostCash} — quti bilan solishtiring."),
                    "", ""));
            }
            var irregular = _attnIrregular; // 2026-12-24 (аудит владельца №11, п. 8): число из фонового чтения, без SQLite в потоке интерфейса
            if (irregular > 0)
                waiting.Add(AttentionRow(false,
                    Tr.T($"Некорректные чеки: {irregular}", $"Туура эмес чектер: {irregular}", $"Irregular receipts: {irregular}",
                        $"Hatalı fişler: {irregular}", $"Noto'g'ri cheklar: {irregular}"),
                    Tr.T("Чеки, которые касса не смогла провести как обычно, — разберите в кассе.",
                        "Касса адаттагыдай өткөрө албаган чектер — кассада карап чыгыңыз.",
                        "Receipts the till could not process as usual — review them in the till.",
                        "Kasanın her zamanki gibi işleyemediği fişler — kasada inceleyin.",
                        "Kassa odatdagidek o'tkaza olmagan cheklar — kassada ko'rib chiqing."),
                    "", "irregular"));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сводка: «Требует внимания» — очередь/некорректные чеки не прочитаны ({ex.Message}).", "WARNING");
        }

        // 2026-12-26 (аудит владельца, п. 9): на узкой «Сводке» плитка «Кассы» уходит под график — проблему касс пишем здесь (OwnerShellWindow.Devices.cs).
        if (DevicesAttentionRow() is { } devicesRow)
            (_devicesOnline == 0 ? urgent : waiting).Add(devicesRow);

        // 2026-12-16 (аудит 16.12, дыра 5): «Товары ниже закупки: N» — частая причина отказа «Цена ниже закупки» на кассе (закупку записали за упаковку). Только тем, кто видит закупку;
        // нажатие открывает Нур Советника с готовым списком (AdvisorStockQuery, Kind.BelowCost: без ИИ, с выгрузкой в Excel).
        if (_attnBelowCost > 0 && _navButtons.ContainsKey("aiadvisor") && WarehouseWindow.RevisionShowPurchase)
            waiting.Add(AttentionActionRow(false,
                Tr.T($"Товары ниже закупки: {_attnBelowCost}", $"Сатып алуудан төмөн товарлар: {_attnBelowCost}", $"Products below purchase price: {_attnBelowCost}",
                    $"Alışın altındaki ürünler: {_attnBelowCost}", $"Xariddan past mahsulotlar: {_attnBelowCost}"),
                Tr.T("Список", "Тизме", "List", "Liste", "Ro'yxat"), OpenBelowCostList));

        var restock = Tr.T("Пополнение", "Толуктоо", "Restock", "Stok yenileme", "To'ldirish");
        foreach (var p in _attnStock)
        {
            var left = p.Quantity <= 0
                ? Tr.T("Нет в наличии", "Жок", "Out of stock", "Stokta yok", "Mavjud emas")
                : Tr.T($"Осталось {Qty(p.Quantity)}", $"{Qty(p.Quantity)} калды", $"{Qty(p.Quantity)} left", $"{Qty(p.Quantity)} kaldı", $"{Qty(p.Quantity)} qoldi")
                  + (string.IsNullOrWhiteSpace(p.Unit) ? "" : " " + p.Unit);
            (p.Quantity <= 0 ? urgent : waiting).Add(AttentionRow(p.Quantity <= 0, p.Name, left, restock, "restock"));
        }
        if (_attnStockMore > 0)
            waiting.Add(AttentionRow(false,
                Tr.T($"Ещё товаров на исходе: {_attnStockMore}", $"Дагы түгөнүп бараткан товарлар: {_attnStockMore}", $"{_attnStockMore} more items running low",
                    $"Azalan {_attnStockMore} ürün daha", $"Yana {_attnStockMore} ta mahsulot tugayapti"),
                // 2026-10-20, аудит программы владельца: «на исходе 81» ≠ «Заканчивается 154» на Складе — правила разные, пишем какое.
                // 2026-10-27, С-7: порог теперь один (меньше 10) — подпись говорит, откуда число, и что оно совпадает со Складом.
                // 2026-12-05: одно правило с сервером — «ниже минимума» только у товаров с «Минимальным остатком»; без порога 10.
                Tr.T("Нет в наличии или не выше минимального остатка товара — то же правило, что на Складе",
                    "Калдыкта жок же товардын минималдуу калдыгынан жогору эмес — Кампадагыдай эреже",
                    "Out of stock or at or below the product's minimum — the same rule as in Warehouse",
                    "Stokta yok veya ürünün asgarisinde/altında — Depodaki ile aynı kural",
                    "Mavjud emas yoki mahsulot minimumidan oshmaydi — Ombordagi qoida"),
                restock, "restock"));

        foreach (var row in urgent.Concat(waiting))
            AttentionList.Children.Add(row);
        AttentionList.IsVisible = AttentionList.Children.Count > 0;
        // 2026-12-03: пока над списком есть ненулевые «Сроки / Заканчивается / Нет в наличии» (OwnerShellWindow.Bell.cs), «Всё в порядке» не пишем.
        var counts = _noticeSnapshot.Counts;
        var noticesWait = AttentionSummary.IsVisible && counts.ExpiryProducts + counts.Low + counts.OutOfStock > 0;
        AttentionEmptyText.IsVisible = AttentionList.Children.Count == 0 && !noticesWait;
        // 2026-11-06 (Б-4): без связи блок не висит на «Загрузка…» — через 15 с (или сразу при известном обрыве связи) честно: данных сервера нет, показано своё.
        var dataLoaded = _attnStockLoaded && _attnDebtsLoaded && AttentionRentalsLoaded;
        var noLink = _offline || ServerOutageMonitor.IsOutage || OfflineModeHelper.SellLocally || SessionExpiryMonitor.IsExpired
                     || DateTime.UtcNow - _attnCreatedUtc > TimeSpan.FromSeconds(15);
        AttentionEmptyText.Text = dataLoaded
            ? Tr.T("Всё в порядке — срочных дел нет", "Баары жайында — шашылыш иш жок", "All good — nothing urgent",
                "Her şey yolunda — acil bir şey yok", "Hammasi joyida — shoshilinch ish yo'q")
            : noLink
                ? Tr.T("Нет данных с сервера — здесь только то, что хранится на этом компьютере.",
                    "Серверден маалымат жок — бул жерде ушул компьютерде сакталгандар гана.",
                    "No data from the server — only what is stored on this computer is shown.",
                    "Sunucudan veri yok — yalnızca bu bilgisayarda saklananlar gösteriliyor.",
                    "Serverdan ma'lumot yo'q — faqat shu kompyuterda saqlanganlar ko'rsatilgan.")
                : Tr.T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");
    }

    /// <summary>«№22 Арслан — Аренда бетономешалки» (и «ещё N», если прокатов несколько).</summary>
    private static string RentalLine(IReadOnlyList<NurMarketKassa.Services.Api.RentalDto> list)
    {
        var r = list[0];
        var line = $"№{r.Number} {r.ClientName} — {string.Join(", ", r.Items.Select(i => i.Label))}";
        if (list.Count > 1)
            line += "\n" + Tr.T($"и ещё {list.Count - 1}", $"дагы {list.Count - 1}", $"and {list.Count - 1} more", $"ve {list.Count - 1} tane daha", $"yana {list.Count - 1} ta");
        return line;
    }

    /// <summary>Строка блока. Действие — нажатие того же пункта меню (права и тариф проверяет он); пункта нет — строка без действия.</summary>
    /// <param name="direct">2026-12-17: своё действие вместо нажатия пункта меню (строка о сроке подписки открывает оплату, даже если пункта «Оплата тарифа» нет в меню — скрыт в «Разделах меню»).</param>
    private Control AttentionRow(bool urgent, string title, string? sub, string action, string navKey, Action? direct = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 10, 0) };
        UseBrush(dot, Shape.FillProperty, urgent ? "BrushDanger" : "BrushWarning");
        grid.Children.Add(dot);

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        // 2026-12-23 (аудит владельца №6, дизайн): кегли — ресурсы темы (ThemedText), а не числа
        var head = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontBody") { Text = title, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
        UseBrush(head, TextBlock.ForegroundProperty, "BrushText");
        texts.Children.Add(head);
        if (!string.IsNullOrWhiteSpace(sub))
        {
            var note = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontSmall") { Text = sub, TextWrapping = TextWrapping.Wrap };
            UseBrush(note, TextBlock.ForegroundProperty, "BrushTextSoft");
            texts.Children.Add(note);
        }
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        Button? navButton = null;
        if (direct is null && !_navButtons.TryGetValue(navKey, out navButton))
            return new Border { Classes = { "attnRow" }, Child = grid };

        var go = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontSmall")
        {
            Text = action + " ›",
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        UseBrush(go, TextBlock.ForegroundProperty, "BrushText");
        Grid.SetColumn(go, 2);
        grid.Children.Add(go);
        var button = new Button { Classes = { "attnRow" }, Content = grid };
        button.Click += (_, _) =>
        {
            if (direct is not null)
                direct();
            else
                navButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        return button;
    }

    /// <summary>2026-12-16: «Товары ниже закупки» — Нур Советник со списком, который строит сама программа (без ИИ).</summary>
    private void OpenBelowCostList()
    {
        if (!_navButtons.TryGetValue("aiadvisor", out var nav))
            return;
        nav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (_activeSection is { Key: "aiadvisor", Window: AiAdvisorWindow advisor })
            _ = advisor.ShowBelowCostListAsync();
    }

    /// <summary>2026-10-18, девятый круг (п.8): строка с действием «Повторить» (без перехода в раздел).</summary>
    private Control AttentionRetryRow(string title, string action, Action retry) => AttentionActionRow(true, title, action, retry);

    /// <summary>2026-12-16: строка блока с собственным действием (красная точка — срочно, оранжевая — ждёт).</summary>
    private Control AttentionActionRow(bool urgent, string title, string action, Action retry)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 10, 0) };
        UseBrush(dot, Shape.FillProperty, urgent ? "BrushDanger" : "BrushWarning");
        grid.Children.Add(dot);
        // 2026-12-23 (аудит владельца №6, дизайн): кегли — ресурсы темы (ThemedText), а не числа
        var head = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontBody") { Text = title, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        UseBrush(head, TextBlock.ForegroundProperty, "BrushText");
        Grid.SetColumn(head, 1);
        grid.Children.Add(head);
        var go = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontSmall") { Text = action + " ›", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        UseBrush(go, TextBlock.ForegroundProperty, "BrushText");
        Grid.SetColumn(go, 2);
        grid.Children.Add(go);
        var button = new Button { Classes = { "attnRow" }, Content = grid };
        Avalonia.Automation.AutomationProperties.SetName(button, title + " — " + action);
        button.Click += (_, _) => retry();
        return button;
    }

    private void AskAi_Click(object? sender, RoutedEventArgs e)
    {
        if (_navButtons.TryGetValue("aiadvisor", out var button))
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>Узкая шапка (1024×768, телефон): у «Спросить Нур Советника» остаётся значок с подсказкой — иначе заголовок
    /// «Сводка» сжимается до нуля.</summary>
    private void FitHeaderTools()
    {
        if (AskAiText is null || HeaderGrid.Bounds.Width <= 0)
            return;
        var width = HeaderGrid.Bounds.Width;
        FitHeaderRows(width);
        // 2026-10-18, ревью О2: меню стало 308 — на 1366 шапка ~1020 и порог «уже 1060» прятал подпись Советника, хотя место
        // есть (дата переносится). Теперь подпись остаётся, если помещаются заголовок, «Обновить», период, полная кнопка и кнопки
        // окна. Значок без подписи — с подсказкой и именем для диктора (ApplyTexts).
        var compact = _phoneLayout || width < AskAiFullWidthNeeded();
        AskAiText.IsVisible = !compact;
        AskAiButton.Padding = compact ? new Thickness(11, 0) : new Thickness(14, 0);
        if (_dateFull.Length > 0)
            DateText.Text = _phoneLayout || width < 1060 ? _dateShort : _dateFull;
        // 2026-10-18, этап О2: плашка проката в полосе над разделом — на узкой полосе без чисел (они в подсказке), ещё уже —
        // без заголовка (значок, «Открыть прокат» и ✕), чтобы кнопки окна не уходили за край.
        // 2026-10-19, вид «Вкладки»: плашка — в полосе вкладок (шапка раздела скрыта), ширина — по этой полосе.
        var alertWidth = TabsMenu && TabsBar.Bounds.Width > 0 ? TabsBar.Bounds.Width : width;
        RentalAlertText.IsVisible = alertWidth >= 1000;
        RentalAlertTitle.IsVisible = alertWidth >= 640;
    }

    /// <summary>Ширина шапки, при которой «Спросить Нур Советника» помещается с подписью.</summary>
    private double AskAiFullWidthNeeded()
    {
        double TextWidth(string? text, double size) => string.IsNullOrEmpty(text) ? 0 : new FormattedText(text, UiCulture,
            FlowDirection.LeftToRight, new Typeface(AskAiText.FontFamily, FontStyle.Normal, FontWeight.Bold), size, null).Width;
        var segment = OverviewTools.Children.OfType<Border>().FirstOrDefault()?.Bounds.Width ?? 0;
        if (segment <= 0)
            segment = 340;
        // «Обновить» 36 + промежуток 10 + период + 10 + кнопка (значок 18, промежуток 8, подпись, поля 28) + правое поле 18.
        var tools = 36 + 10 + segment + 10 + 18 + 8 + TextWidth(AskAiText.Text, 14) + 28 + 18;
        if (_sectionHelpButton is { IsVisible: true } help && ReferenceEquals(help.Parent, OverviewTools))
            tools += 10 + Math.Max(36, help.DesiredSize.Width); // 2026-12-26: «?» «Сводки» на узком окне — в этом же ряду (OwnerShellWindow.Help.cs)
        // 2026-10-19: у «Вкладок» кнопки окна — в полосе вкладок, не в шапке сводки.
        // 2026-12-03: рядом с кнопками окна — колокольчик уведомлений.
        var captions = TabsMenu ? 0 : 140 + BellRoom;
        // 2026-12-03: с колокольчиком во второй строке учитываем и «Год назад» — иначе подпись Советника уезжала в третью строку.
        if (_headerTwoRows && BellRoom > 0)
            tools += OverviewTools.Children.OfType<Border>().Skip(1).Where(x => x.IsVisible).Sum(x => x.DesiredSize.Width);
        // В две строки инструменты стоят под заголовком; в одну — рядом с ним (заголовку — не меньше его ширины).
        return _headerTwoRows ? tools + captions : TextWidth(DashboardTitle.Text, 28) + 12 + tools + captions;
    }

    /// <summary>2026-12-03: сколько нужно шапке «Сводки» в одну строку, когда есть колокольчик: заголовок целиком, инструменты (Советник — значком) и кнопки окна.</summary>
    private double OneRowWithBellNeeded()
    {
        if (string.IsNullOrEmpty(DashboardTitle.Text))
            return 0;
        var title = new FormattedText(DashboardTitle.Text, UiCulture, FlowDirection.LeftToRight,
            new Typeface(DashboardTitle.FontFamily, FontStyle.Normal, DashboardTitle.FontWeight), DashboardTitle.FontSize, null).Width;
        var tools = OverviewTools.Children.Where(x => x.IsVisible && !ReferenceEquals(x, AskAiButton)).Sum(x => x.DesiredSize.Width)
                    + (AskAiButton.IsVisible ? 44 : 0) + 18;
        return title + 12 + tools + 140 + BellRoom;
    }

    private bool _headerTwoRows;

    /// <summary>2026-10-18, этап О2: меню стало шире (76 + 232), и на 1024×768 заголовок «Сводки» сжимался до «Сво…». На узкой
    /// шапке «Сводки» (не телефон) — две строки: заголовок с датой, под ним «Обновить», период и Советник.</summary>
    private void FitHeaderRows(double width)
    {
        // 2026-12-03: колокольчик занял место — в одну строку, только если заголовок «Сводки» целиком помещается рядом с инструментами.
        var twoRows = !_phoneLayout && OverviewTools.IsVisible && (width < 860 || BellRoom > 0 && width < OneRowWithBellNeeded());
        if (twoRows == _headerTwoRows)
            return;
        _headerTwoRows = twoRows;
        if (twoRows)
        {
            HeaderGrid.RowDefinitions = new RowDefinitions("Auto,Auto");
            Grid.SetRow(OverviewTools, 1);
            Grid.SetColumn(OverviewTools, Grid.GetColumn(TitlePanel));
            OverviewTools.HorizontalAlignment = HorizontalAlignment.Left;
            OverviewTools.Margin = new Thickness(0, 10, 0, 0);
            return;
        }
        // Строки шапки на телефоне задаёт PlacePeriodSegment (OwnerShellWindow.Phone.cs) — их не трогаем.
        if (!_phoneLayout)
            HeaderGrid.RowDefinitions = new RowDefinitions();
        Grid.SetRow(OverviewTools, 0);
        Grid.SetColumn(OverviewTools, Grid.GetColumn(TitlePanel) + 1);
        OverviewTools.ClearValue(HorizontalAlignmentProperty);
        OverviewTools.Margin = _phoneLayout ? new Thickness(0) : new Thickness(0, 6, 18, 0);
    }

    private string _dateFull = "";
    private string _dateShort = "";
}
