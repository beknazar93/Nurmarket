using NurMarketKassa.Core.Application;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (1.18.2, задача 2 «Акт списания из нескольких товаров одним документом»; у конкурентов так списывают разом весь бой/просрочку/подарки):
/// сервер уже принимает в одном документе ревизии много строк (CreateSessionAsync + ApplySessionAsync) — акт и есть такой документ: у каждой строки
/// «свежий остаток минус списываемое», причина одна на документ (примечание у серверного документа одно). Ничего нового от сервера не нужно.
/// Защиты те же, что у одиночного списания (<see cref="ProductActions.ChangeStockAsync"/>): остаток читается с сервера перед созданием; списать больше остатка нельзя;
/// после обрыва на «провести» повтор сначала спрашивает сервер о прошлом документе и не списывает второй раз. Без связи акт не принимается:
/// офлайн-очередь списания — по одному товару.</summary>
public static class WriteOffAct
{
    public const int MaxLines = 100;
    public const int MaxComment = 100;
    private const long PendingLifetimeMs = PendingStockActsStore.LifeMs; // 2026-12-23 (п. 9): было 10 минут в памяти — теперь сутки и на диске

    public sealed record Item(string ProductId, double Quantity);

    /// <summary>Unknown — исход неизвестен (обрыв на «провести»): повторить тем же составом, касса проверит прошлый документ.</summary>
    public sealed record Result(bool Ok, string Message, int Lines = 0, double Cost = 0, bool Unknown = false);

    private sealed record Written(CatalogProductTileVm Product, double Before, double Target, double Quantity, double UnitCost);

    private sealed record Pending(string SessionId, long Tick, string Signature, IReadOnlyList<Written> Lines, string HistoryReason, string? Actor);

    // 2026-12-23 (аудит №3 кассы, п. 9, Б-4): незавершённый акт списания — и на диске (PendingStockActsStore): «Провести» без ответа + перезапуск кассы больше не
    // приводит к повторному списанию от уже уменьшенного остатка — после перезапуска касса сначала спросит сервер о прошлом документе.
    private static Pending? _pendingMem;
    private static bool _pendingLoaded;

    private static Pending? _pending
    {
        get
        {
            if (!_pendingLoaded)
            {
                _pendingLoaded = true;
                _pendingMem ??= FromDisk(PendingStockActsStore.LoadWriteOff());
            }
            return _pendingMem;
        }
        set
        {
            _pendingMem = value;
            _pendingLoaded = true;
            PendingStockActsStore.SaveWriteOff(value is null ? null : new PendingStockActsStore.WriteOffDto
            {
                SessionId = value.SessionId,
                AtUtc = DateTime.UtcNow - TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - value.Tick)),
                Signature = value.Signature,
                HistoryReason = value.HistoryReason,
                Actor = value.Actor,
                Lines = value.Lines.Select(l => new PendingStockActsStore.WriteOffLineDto
                    { ProductId = l.Product.Id, Before = l.Before, Target = l.Target, Quantity = l.Quantity, UnitCost = l.UnitCost }).ToList(),
            });
        }
    }

    private static Pending? FromDisk(PendingStockActsStore.WriteOffDto? d)
    {
        if (d is null)
            return null;
        var lines = new List<Written>();
        foreach (var l in d.Lines)
        {
            if (ProductActions.Find(l.ProductId) is { } product && string.Equals(product.Id, l.ProductId, StringComparison.OrdinalIgnoreCase))
                lines.Add(new Written(product, l.Before, l.Target, l.Quantity, l.UnitCost));
            else
                PosLogger.Log($"Акт списания с диска: товар {l.ProductId} не найден в каталоге — строка не восстановлена.", "WARNING");
        }
        PosLogger.Log($"Акт списания: найден документ {d.SessionId} без ответа сервера (до перезапуска) — повтор сначала проверит его.", "WARNING");
        return new Pending(d.SessionId, Environment.TickCount64 - (long)Math.Max(0, (DateTime.UtcNow - d.AtUtc).TotalMilliseconds), d.Signature, lines, d.HistoryReason, d.Actor);
    }

    /// <summary>2026-12-23: только для тестов — имитация перезапуска кассы (память очищена, запись на диске остаётся).</summary>
    internal static void SimulateRestartForTests()
    {
        _pendingMem = null;
        _pendingLoaded = false;
    }
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Строка проведённого списания из серверного документа (любой кассы компании).</summary>
    /// <summary>2026-12-06 (волна 4, отмена актов): ActId — номер акта на сервере; Cancelled — акт отменён обратным актом (CancelledUtc/CancelledBy — когда и кто).</summary>
    public sealed record ServerLine(string ProductId, string Name, double Quantity, string Reason, string Cashier, DateTime CreatedUtc,
        string ActId = "", bool Cancelled = false, DateTime? CancelledUtc = null, string CancelledBy = "");

    /// <summary>Списания из серверных документов ревизии: проведённые, с пометкой «Списание…», строки с убылью; причина — текст после двоеточия без хвоста
    /// с количеством. Общее для вкладки «Списание» и полного отчёта у владельца.</summary>
    public static IEnumerable<ServerLine> ServerLines(IEnumerable<InventoryAct> acts, bool includeCancelled = false)
    {
        var list = acts as IReadOnlyList<InventoryAct> ?? acts.ToList();
        var index = new StockActReversal.CancelIndex(list);
        foreach (var act in list)
        {
            if (!act.IsApplied || !act.Note.TrimStart().StartsWith("Списание", StringComparison.OrdinalIgnoreCase))
                continue;
            // 2026-12-06 (волна 4): отменённый акт (есть проведённый «Отмена акта <id>») отчёты не считают; обратный акт со «Списание» не начинается и сюда не попадает.
            var cancelled = index.StateOf(act) == StockActReversal.ActState.Cancelled;
            if (cancelled && !includeCancelled)
                continue;
            var info = cancelled ? index.CancelInfo(act.Id) : null;
            var reason = act.Note;
            var colon = reason.IndexOf(':');
            if (colon >= 0)
                reason = reason[(colon + 1)..].Trim();
            reason = System.Text.RegularExpressions.Regex.Replace(reason, @"\s*\([\d.,\s]+\)\s*$", "");
            foreach (var line in act.Lines)
                if (line.Delta < 0)
                    yield return new ServerLine(line.ProductId, line.Name, -line.Delta, reason, act.CreatedByName, act.CreatedUtc, act.Id, cancelled, info?.WhenUtc, info?.By ?? "");
        }
    }

    /// <summary>Местная запись журнала уже есть на сервере: тот же товар и количество, разница во времени до 15 минут.</summary>
    public static bool IsSameWriteOff(ServerLine server, string productName, double quantity, DateTime createdUtc) =>
        string.Equals(server.Name, productName, StringComparison.OrdinalIgnoreCase)
        && Math.Abs(server.Quantity - quantity) < 0.001 && Math.Abs((server.CreatedUtc - createdUtc).TotalMinutes) <= 15;

    /// <summary>Забыть незавершённый документ (для тестов и смены компании).</summary>
    public static void Reset() => _pending = null;

    /// <summary>Закупочная цена товара для суммы акта — как у одиночного списания (нет закупочной — цена продажи).</summary>
    public static double UnitCost(CatalogProductTileVm product) =>
        Math.Max(0, product.PurchasePrice > 0 ? product.PurchasePrice : LocalCartService.ParsePrice(product.PriceLine));

    /// <summary>Примечание документа на сервере: причина по-русски (ключ), комментарий, в скобках общее количество — тот же вид, что у одиночного
    /// списания, поэтому «История списаний» других компьютеров показывает причину без хвоста.</summary>
    public static string ServerNote(string reasonRu, string? comment, double totalQuantity)
    {
        var extra = CleanComment(comment);
        return $"Списание: {reasonRu}{(extra.Length > 0 ? " — " + extra : "")} ({ProductActions.Qty(totalQuantity)})";
    }

    /// <summary>2026-12-04 (живая проверка): причина без комментария — для итогов «Истории списаний»: «Подарок — к 8 марта» и «Подарок» считались разными причинами.</summary>
    public static string ReasonOnly(string? reason)
    {
        var text = (reason ?? "").Trim();
        var dash = text.IndexOf(" — ", StringComparison.Ordinal);
        return dash > 0 ? text[..dash].TrimEnd() : text;
    }

    public static string CleanComment(string? comment)
    {
        var text = string.Join(' ', (comment ?? "").Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= MaxComment ? text : text[..MaxComment].TrimEnd();
    }

    /// <summary>Провести акт. <paramref name="reasonRu"/> — причина для сервера (по-русски), <paramref name="reasonText"/> — она же на языке кассы для журнала.</summary>
    public static async Task<Result> PostAsync(IReadOnlyList<Item> items, string reasonRu, string reasonText, string? comment, string? actor,
        CancellationToken ct = default)
    {
        if (ProductActions.InventoryApi is not { } api)
            return Fail(Tr.T("Учёт остатков недоступен в этом режиме.", "Бул режимде калдыкты эсепке алуу жеткиликсиз.", "Stock accounting is not available in this mode.", "Stok takibi bu modda kullanılamıyor.", "Bu rejimda qoldiq hisobi mavjud emas."));
        if (items.Count == 0)
            return Fail(Tr.T("Добавьте товары в акт.", "Актыга товарларды кошуңуз.", "Add products to the document.", "Belgeye ürün ekleyin.", "Hujjatga mahsulot qo'shing."));
        if (items.Any(i => !double.IsFinite(i.Quantity) || i.Quantity <= 0))
            return Fail(Tr.T("У каждой строки должно быть количество больше нуля.", "Ар бир сапта сан нөлдөн чоң болушу керек.", "Every line needs a quantity above zero.", "Her satırda sıfırdan büyük miktar olmalı.", "Har bir qatorda miqdor noldan katta bo'lishi kerak."));

        var wanted = items.GroupBy(i => i.ProductId, StringComparer.OrdinalIgnoreCase).Select(g => new Item(g.Key, g.Sum(i => i.Quantity))).ToList();
        if (wanted.Count > MaxLines)
            return Fail(Tr.T($"В одном акте не больше {MaxLines} товаров.", $"Бир актыда {MaxLines} товардан ашпашы керек.", $"No more than {MaxLines} products in one document.", $"Bir belgede en fazla {MaxLines} ürün olabilir.", $"Bitta hujjatda {MaxLines} tadan ko'p mahsulot bo'lmaydi."));
        var products = new List<(CatalogProductTileVm Product, double Quantity)>();
        foreach (var item in wanted)
        {
            if (ProductActions.Find(item.ProductId) is not { } product)
                return Fail(Tr.T("Товар из акта не найден в каталоге — обновите каталог и соберите акт заново.", "Актыдагы товар каталогдон табылган жок — каталогду жаңыртып, актыны кайра түзүңүз.",
                    "A product of the document is not in the catalog — refresh the catalog and rebuild the document.", "Belgedeki bir ürün katalogda yok — kataloğu yenileyip belgeyi yeniden oluşturun.",
                    "Hujjatdagi mahsulot katalogda topilmadi — katalogni yangilab, hujjatni qayta tuzing."));
            products.Add((product, item.Quantity));
        }

        if (OfflineModeHelper.SellLocally)
            return Fail(Tr.T("Нет связи с сервером: акт из нескольких товаров проводится только при связи. Списание по одному товару работает и без интернета.",
                "Сервер менен байланыш жок: бир нече товардан турган акт байланыш болгондо гана өткөрүлөт. Бир товарды эсептен чыгаруу интернетсиз да иштейт.",
                "No server connection: a multi-product document can be posted only online. Writing off one product works offline too.",
                "Sunucu bağlantısı yok: çok ürünlü belge yalnızca bağlantı varken işlenir. Tek ürün düşümü internetsiz de çalışır.",
                "Server bilan aloqa yo'q: bir nechta mahsulotli hujjat faqat aloqa borida o'tkaziladi. Bitta mahsulotni hisobdan chiqarish internetsiz ham ishlaydi."));

        if (!await Gate.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
            return Fail(Tr.T("Акт уже проводится — дождитесь ответа.", "Акт өткөрүлүп жатат — жоопту күтүңүз.", "A document is already being posted — wait for the answer.", "Belge zaten işleniyor — yanıtı bekleyin.", "Hujjat allaqachon o'tkazilmoqda — javobni kuting."));

        string? sessionId = null;
        try
        {
            var historyReason = CleanComment(comment) is { Length: > 0 } extra ? reasonText + " — " + extra : reasonText;
            var signature = reasonRu + "|" + CleanComment(comment) + "|"
                + string.Join(';', wanted.OrderBy(i => i.ProductId, StringComparer.OrdinalIgnoreCase).Select(i => i.ProductId + ":" + i.Quantity.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));

            if (await SettlePreviousAsync(api, signature, ct).ConfigureAwait(false) is { } settled)
                return settled;

            foreach (var (product, _) in products)
                if (await ProductActions.UnresolvedChangeAsync(product, api, ct).ConfigureAwait(false) is { } unresolved)
                    return Fail(unresolved);

            var stocks = await ReadStocksAsync(products.Select(p => p.Product).ToList(), ct).ConfigureAwait(false);
            if (stocks is null)
                return Fail(Tr.T("Сервер NurCRM недоступен — остатки не получены, ничего не списано.", "NurCRM сервери жеткиликсиз — калдыктар алынган жок, эч нерсе чыгарылган жок.",
                    "The NurCRM server is unavailable — stock not received, nothing was written off.", "NurCRM sunucusu kullanılamıyor — stok alınamadı, hiçbir şey düşülmedi.",
                    "NurCRM serveri mavjud emas — qoldiqlar olinmadi, hech narsa chiqarilmadi."));

            var lines = new List<Written>();
            var problems = new List<string>();
            for (var i = 0; i < products.Count; i++)
            {
                var (product, quantity) = products[i];
                var current = stocks[i];
                var target = Math.Round(current - quantity, 3);
                if (target >= 0 && InventoryApiService.RoundingNote(target) is not null)
                    target = InventoryApiService.RoundForServer(target); // 2026-12-23: 3 знака, как остаток на сервере (InventoryApiService.Decimals)
                if (target < 0)
                    problems.Add(Tr.T($"«{product.Title}»: списать {ProductActions.Qty(quantity)} нельзя, остаток {ProductActions.Qty(current)}.",
                        $"«{product.Title}»: {ProductActions.Qty(quantity)} чыгарууга болбойт, калдык {ProductActions.Qty(current)}.",
                        $"“{product.Title}”: cannot write off {ProductActions.Qty(quantity)}, stock is {ProductActions.Qty(current)}.",
                        $"«{product.Title}»: {ProductActions.Qty(quantity)} düşülemez, stok {ProductActions.Qty(current)}.",
                        $"«{product.Title}»: {ProductActions.Qty(quantity)} chiqarib bo'lmaydi, qoldiq {ProductActions.Qty(current)}."));
                else if (current - target < 0.0005)
                    problems.Add(Tr.T($"«{product.Title}»: слишком маленькое количество — остаток не изменится.", $"«{product.Title}»: сан өтө кичине — калдык өзгөрбөйт.",
                        $"“{product.Title}”: the quantity is too small — the stock would not change.", $"«{product.Title}»: miktar çok küçük — stok değişmez.", $"«{product.Title}»: miqdor juda kichik — qoldiq o'zgarmaydi."));
                else
                    lines.Add(new Written(product, current, target, Math.Round(current - target, 3), UnitCost(product)));
            }
            if (problems.Count > 0)
                return Fail(string.Join("\n", problems.Take(8)) + (problems.Count > 8 ? "\n…" : "") + "\n"
                    + Tr.T("Ничего не списано.", "Эч нерсе чыгарылган жок.", "Nothing was written off.", "Hiçbir şey düşülmedi.", "Hech narsa chiqarilmadi."));

            var note = ServerNote(reasonRu, comment, lines.Sum(l => l.Quantity));
            sessionId = await api.CreateSessionAsync(note, lines.Select(l => new InventorySessionItem(l.Product.Id, l.Target)).ToList(), ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sessionId))
                return Fail(Tr.T("Сервер не создал документ — ничего не изменено.", "Сервер документ түзгөн жок — эч нерсе өзгөргөн жок.", "The server didn't create the document — nothing changed.", "Sunucu belgeyi oluşturmadı — hiçbir şey değişmedi.", "Server hujjat yaratmadi — hech narsa o'zgarmadi."));
            _pending = new Pending(sessionId, Environment.TickCount64, signature, lines, historyReason, actor);
            // Черновик уже на сервере — проводим без отмены (как у одиночного списания).
            await api.ApplySessionAsync(sessionId, allowNegative: false, CancellationToken.None).ConfigureAwait(false);
            _pending = null;
            return Complete(lines, historyReason, actor, applyToTiles: true, sessionId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Акт списания: сбой {ex.GetType().Name}: {ex.Message}"
                          + (string.IsNullOrWhiteSpace(sessionId) ? "." : $"; черновик ревизии {sessionId} мог остаться непроведённым — проверьте его на NurCRM."), "WARNING");
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                if (ex is OperationCanceledException || PendingIdempotencyKey.IsOutcomeUnknown(ex))
                    return new Result(false, Tr.T("Связь с сервером прервалась — неизвестно, прошёл ли акт. Не меняйте строки и нажмите «Провести» ещё раз: касса сначала проверит прошлый документ и не спишет второй раз.",
                        "Сервер менен байланыш үзүлдү — акт өттүбү, белгисиз. Саптарды өзгөртпөй, «Өткөрүү» баскычын дагы бир жолу басыңыз: касса адегенде мурунку документти текшерет жана эки жолу чыгарбайт.",
                        "The connection was lost — it is unknown whether the document went through. Keep the lines and press “Post” again: the till will first check the previous document and will not write off twice.",
                        "Sunucu bağlantısı koptu — belgenin işlenip işlenmediği bilinmiyor. Satırları değiştirmeden «İşle»ye tekrar basın: kasa önce önceki belgeyi kontrol eder ve iki kez düşmez.",
                        "Server bilan aloqa uzildi — hujjat o'tgani noma'lum. Qatorlarni o'zgartirmay, «O'tkazish»ni yana bosing: kassa avval oldingi hujjatni tekshiradi va ikki marta chiqarmaydi."), Unknown: true);
                _pending = null; // определённый отказ сервера — повтор создаст новый документ
            }
            return Fail(Tr.T("Акт не проведён: ", "Акт өткөрүлгөн жок: ", "The document was not posted: ", "Belge işlenmedi: ", "Hujjat o'tkazilmadi: ") + ServerOutageMonitor.FriendlyError(ex, showServerText: true));
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Прошлый документ без ответа: проведён — записать его в журнал и не списывать второй раз; не проведён, а состав и остатки те же — довести его.
    /// null — прошлое не мешает, можно создавать новый документ.</summary>
    private static async Task<Result?> SettlePreviousAsync(IInventoryApiService api, string signature, CancellationToken ct)
    {
        if (_pending is not { } pending)
            return null;
        if (Environment.TickCount64 - pending.Tick is < 0 or >= PendingLifetimeMs)
        {
            _pending = null;
            return null;
        }

        InventorySessionInfo? info;
        try
        {
            info = await api.GetSessionAsync(pending.SessionId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Акт списания: состояние прошлого документа {pending.SessionId} не получено ({ex.Message}).", "WARNING");
            return Fail(Tr.T("Прошлый акт остался без ответа сервера, и проверить его сейчас не удалось. Повторите позже — чтобы не списать дважды.",
                "Мурунку актыга сервер жооп берген жок, азыр текшерүү мүмкүн болгон жок. Эки жолу чыгарбоо үчүн кийинчерээк кайталаңыз.",
                "The previous document got no answer and could not be checked now. Retry later — to avoid writing off twice.",
                "Önceki belge yanıtsız kaldı ve şu an kontrol edilemedi. İki kez düşmemek için daha sonra tekrar deneyin.",
                "Oldingi hujjat javobsiz qoldi va hozir tekshirib bo'lmadi. Ikki marta chiqarmaslik uchun keyinroq qaytaring."));
        }

        if (info is { IsApplied: true })
        {
            _pending = null;
            var done = Complete(pending.Lines, pending.HistoryReason, pending.Actor, applyToTiles: false, pending.SessionId);
            if (pending.Signature == signature)
                return done;
            return Fail(Tr.T($"Прошлый акт ({pending.Lines.Count} поз.) оказался проведён и записан в журнал. Проверьте строки, чтобы не списать то же дважды, и нажмите «Провести» ещё раз.",
                $"Мурунку акт ({pending.Lines.Count} сап) өткөрүлгөн экен, журналга жазылды. Ошол эле нерсени эки жолу чыгарбоо үчүн саптарды текшерип, «Өткөрүү» баскычын дагы басыңыз.",
                $"The previous document ({pending.Lines.Count} lines) had gone through and is now in the log. Check the lines so nothing is written off twice, then press “Post” again.",
                $"Önceki belge ({pending.Lines.Count} satır) işlenmiş ve günlüğe yazıldı. Aynı şeyi iki kez düşmemek için satırları kontrol edip «İşle»ye tekrar basın.",
                $"Oldingi hujjat ({pending.Lines.Count} qator) o'tgan ekan va jurnalga yozildi. Bir narsani ikki marta chiqarmaslik uchun qatorlarni tekshirib, «O'tkazish»ni yana bosing."));
        }

        if (info is not null && pending.Signature == signature)
        {
            var stocks = await ReadStocksAsync(pending.Lines.Select(l => l.Product).ToList(), ct).ConfigureAwait(false);
            if (stocks is not null && pending.Lines.Select((l, i) => Math.Abs(stocks[i] - l.Before) < 0.0005).All(same => same))
            {
                await api.ApplySessionAsync(pending.SessionId, allowNegative: false, CancellationToken.None).ConfigureAwait(false);
                _pending = null;
                return Complete(pending.Lines, pending.HistoryReason, pending.Actor, applyToTiles: true, pending.SessionId);
            }
        }

        if (info is not null)
            PosLogger.Log($"Акт списания: прошлый документ {pending.SessionId} не проведён и устарел — создаём новый от текущих остатков; старый черновик можно удалить на NurCRM.", "WARNING");
        _pending = null;
        return null;
    }

    /// <summary>Свежие остатки с сервера (не из кэша), не больше 4 запросов сразу; null — хотя бы один не получен.</summary>
    private static async Task<double[]?> ReadStocksAsync(IReadOnlyList<CatalogProductTileVm> products, CancellationToken ct)
    {
        using var slots = new SemaphoreSlim(4);
        var tasks = products.Select(async product =>
        {
            await slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var detail = await PosApp.CatalogApi.ProductsDetailAsync(product.Id, ct).ConfigureAwait(false);
                return detail is { } el ? StockSyncService.ResolveStockQuantity(el, product.MustWeigh) : (double?)null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Акт списания: остаток «{product.Title}» не получен ({ex.Message}).", "WARNING");
                return null;
            }
            finally
            {
                slots.Release();
            }
        }).ToList();
        var found = await Task.WhenAll(tasks).ConfigureAwait(false);
        return found.All(s => s is not null) ? found.Select(s => s!.Value).ToArray() : null;
    }

    /// <summary>Документ проведён: остатки в кассе, журнал списаний и «Списания» смены — по строке на товар, как у одиночного списания.</summary>
    private static Result Complete(IReadOnlyList<Written> lines, string historyReason, string? actor, bool applyToTiles, string sessionId)
    {
        var cost = 0.0;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var product = line.Product;
            try
            {
                if (applyToTiles)
                {
                    StockSyncService.ApplyQuantityToTileOnUi(product, line.Target, product.MustWeigh);
                    CatalogCacheService.PersistProductStock(product.Id, line.Target, product.MustWeigh);
                }
                else
                    StockSyncService.ScheduleStockReread(product.Id, TimeSpan.Zero);

                WriteOffHistoryStore.Append(product.Id, product.Title, line.Quantity, historyReason, actor ?? PosApp.CurrentUserDisplayName ?? PosApp.CurrentUserId,
                    line.UnitCost > 0 ? line.UnitCost : null, notify: i == lines.Count - 1);
                if (line.UnitCost > 0)
                    ShiftEventsStore.Record(ShiftEventsStore.KindWriteOff, PosApp.ActiveShiftId, ShiftEventsStore.OperationKey(product.Id + ":" + DateTime.UtcNow.Ticks), line.Quantity * line.UnitCost, product.Title);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Акт списания: журнал по «{product.Title}» не записан ({ex.Message}).", "WARNING");
            }
            cost += line.Quantity * line.UnitCost;
        }

        InventoryApiService.InvalidateActsCache();
        PosLogger.Log($"Акт списания {sessionId} проведён: товаров {lines.Count}, сумма по закупке {cost:0.##} ({historyReason}).", "STOCK");
        return new Result(true, Tr.T($"Акт списания проведён: товаров {lines.Count}.", $"Эсептен чыгаруу актысы өткөрүлдү: товар {lines.Count}.", $"Write-off document posted: {lines.Count} products.",
            $"Düşüm belgesi işlendi: {lines.Count} ürün.", $"Hisobdan chiqarish hujjati o'tkazildi: {lines.Count} mahsulot."), lines.Count, cost);
    }

    private static Result Fail(string message) => new(false, message);
}
