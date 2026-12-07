using System.Text.RegularExpressions;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-07: сервер научился отменять акт сам (POST inventory/sessions/{id}/void/, 7 суток) — это основной путь; обратный акт, описанный ниже, остаётся
/// только для сервера без этого адреса и чтобы дописать отмену, начатую обратными актами.
/// 2026-12-06 (ТЗ «Склад лучше UMAG», волна 4; решение владельца: отменять проведённые документы могут владелец и администратор, кассир — нет):
/// отмена проведённого акта списания или ревизии ОБРАТНЫМ актом. Исходный акт не удаляется и не правится. Для каждой строки исходного акта берётся обратная разница:
/// новый акт <c>inventory/sessions</c> с фактом «свежий остаток с сервера минус разница исходного акта» (сервер при проведении сам считает разницу с текущим остатком —
/// продажи, сделанные после акта, не затрагиваются), примечание «Отмена акта &lt;id&gt;: причина». Новых адресов сервера не нужно: те же create/apply/get/list, что у
/// <see cref="WriteOffAct"/>. Связь «акт — отмена» держится только на тексте примечания (поля «reverses» на сервере нет — вопрос Умару): акт считается отменённым, если среди
/// проведённых актов есть обратный с его номером. Большой акт отменяется частями по <see cref="PartSize"/> строк («Отмена акта &lt;id&gt; 2/3: …») — после обрыва повтор
/// пропускает уже проведённые части. Если после акта товар ушёл в минус (его уже продали) — отмена не проводится, ничего не меняется, список строк показан.</summary>
public static class StockActReversal
{
    public const string NotePrefix = "Отмена акта ";
    public const int PartSize = 500;
    public const int MaxReason = WriteOffAct.MaxComment;
    private const long PendingLifetimeMs = 600_000;

    /// <summary>Что записано в примечании обратного акта: номер исходного акта и номер части (1 из 1 — без пометки).</summary>
    public sealed record Mark(string ActId, int Part, int Parts);

    public enum ActState
    {
        /// <summary>Проведён, не отменён — отменять можно.</summary>
        Active,
        /// <summary>Есть проведённый обратный акт (все части).</summary>
        Cancelled,
        /// <summary>Отмена начата, проведены не все части — повтор допишет остальные.</summary>
        PartlyCancelled,
        /// <summary>Это сам обратный акт — отменять отмену нельзя.</summary>
        Reversal,
        /// <summary>Черновик / не проведён — отменять нечего.</summary>
        NotApplied,
    }

    private static readonly Regex NoteRx = new(@"^\s*Отмена акта\s+(?<id>[^\s:]+)(?:\s+(?<n>\d+)/(?<m>\d+))?\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Примечание обратного акта: «Отмена акта &lt;id&gt;[ n/m]: причина».</summary>
    public static string ReverseNote(string actId, int part, int parts, string reason) =>
        $"{NotePrefix}{actId}{(parts > 1 ? $" {part}/{parts}" : "")}: {WriteOffAct.CleanComment(reason)}";

    /// <summary>Разбор примечания: null — это не обратный акт.</summary>
    public static Mark? ParseReversal(string? note)
    {
        var m = NoteRx.Match(note ?? "");
        if (!m.Success)
            return null;
        var part = m.Groups["n"].Success && int.TryParse(m.Groups["n"].Value, out var n) ? n : 1;
        var parts = m.Groups["m"].Success && int.TryParse(m.Groups["m"].Value, out var t) ? t : 1;
        return new Mark(m.Groups["id"].Value, Math.Max(1, part), Math.Max(part, parts));
    }

    /// <summary>Какие акты из списка отменены (по проведённым обратным актам). Строится один раз на список.</summary>
    public sealed class CancelIndex
    {
        private readonly Dictionary<string, List<(Mark Mark, InventoryAct Act)>> _by = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, InventoryAct> _voided = new(StringComparer.OrdinalIgnoreCase); // 2026-12-07: отменённые самим сервером

        public CancelIndex(IEnumerable<InventoryAct> acts)
        {
            foreach (var act in acts)
            {
                if (act.IsVoided)
                {
                    _voided[act.Id] = act;
                    continue; // отменённый обратный акт уже ничего не отменяет
                }
                if (!act.IsApplied || ParseReversal(act.Note) is not { } mark)
                    continue;
                if (!_by.TryGetValue(mark.ActId, out var list))
                    _by[mark.ActId] = list = new();
                list.Add((mark, act));
            }
        }

        public ActState StateOf(InventoryAct act)
        {
            if (act.IsVoided)
                return ActState.Cancelled; // 2026-12-07
            if (ParseReversal(act.Note) is not null)
                return act.IsApplied ? ActState.Reversal : ActState.NotApplied;
            if (!act.IsApplied)
                return ActState.NotApplied;
            if (!_by.TryGetValue(act.Id, out var list) || list.Count == 0)
                return ActState.Active;
            var total = list.Max(x => x.Mark.Parts);
            return DoneParts(act.Id).Count >= total ? ActState.Cancelled : ActState.PartlyCancelled;
        }

        public HashSet<int> DoneParts(string actId) =>
            _by.TryGetValue(actId, out var list) ? list.Select(x => x.Mark.Part).ToHashSet() : new HashSet<int>();

        /// <summary>Когда и кто отменил (последняя проведённая часть); null — не отменялся.</summary>
        public (DateTime WhenUtc, string By)? CancelInfo(string actId)
        {
            if (_voided.TryGetValue(actId, out var v))
                return (v.VoidedUtc ?? DateTime.MinValue, v.VoidedByName); // 2026-12-07
            if (!_by.TryGetValue(actId, out var list) || list.Count == 0)
                return null;
            var last = list.OrderByDescending(x => x.Act.CreatedUtc).First().Act;
            return (last.CreatedUtc, last.CreatedByName);
        }
    }

    public sealed record PlanLine(string ProductId, string Name, double Current, double Delta, double Target);

    public sealed record PlanPart(int Number, IReadOnlyList<PlanLine> Lines);

    public sealed record SourcePlan(InventoryAct Act, int Parts, IReadOnlyList<PlanPart> Pending);

    public sealed record Plan(IReadOnlyList<SourcePlan> Sources, IReadOnlyList<string> Problems)
    {
        public int LineCount => Sources.Sum(s => s.Pending.Sum(p => p.Lines.Count));
    }

    /// <summary>Строки исходного акта для отмены: разница по товару суммарно, нулевые отброшены (порядок — как в акте).</summary>
    public static List<(string ProductId, string Name, double Delta)> ReversibleLines(InventoryAct act) =>
        act.Lines.GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.First().Name, Delta: Math.Round(g.Sum(l => l.Delta), 3)))
            .Where(l => Math.Abs(l.Delta) >= 0.0005).ToList();

    /// <summary>На сколько частей режется отмена акта.</summary>
    public static int PartCount(InventoryAct act) => Math.Max(1, (ReversibleLines(act).Count + PartSize - 1) / PartSize);

    /// <summary>Чистый расчёт: что и до какого значения вернуть. <paramref name="stocks"/> — свежие остатки с сервера по товару; <paramref name="settled"/> — уже проведённые части
    /// (по списку актов и по прошлой попытке без ответа). Минус после отмены — в <see cref="Plan.Problems"/>, проводить такой план нельзя.</summary>
    public static Plan BuildPlan(IReadOnlyList<InventoryAct> sources, CancelIndex index, IReadOnlyDictionary<string, double> stocks, ISet<(string ActId, int Part)>? settled = null)
    {
        var problems = new List<string>();
        var result = new List<SourcePlan>();
        foreach (var act in sources)
        {
            var lines = ReversibleLines(act);
            if (lines.Count == 0)
            {
                problems.Add(Tr.T("В акте нет изменений остатка — отменять нечего.", "Актыда калдыктын өзгөрүүсү жок — жокко чыгара турган нерсе жок.",
                    "The document has no stock changes — nothing to cancel.", "Belgede stok değişikliği yok — iptal edilecek bir şey yok.", "Hujjatda qoldiq o'zgarishi yo'q — bekor qiladigan narsa yo'q."));
                continue;
            }
            var chunks = lines.Chunk(PartSize).ToList();
            var done = index.DoneParts(act.Id);
            var pending = new List<PlanPart>();
            for (var i = 0; i < chunks.Count; i++)
            {
                var number = i + 1;
                if (done.Contains(number) || settled?.Contains((act.Id, number)) == true)
                    continue;
                var planLines = new List<PlanLine>();
                foreach (var (productId, name, delta) in chunks[i])
                {
                    if (!stocks.TryGetValue(productId, out var current))
                        continue;
                    var target = Math.Round(current - delta, 3);
                    if (target >= 0 && InventoryApiService.RoundingNote(target) is not null)
                        target = InventoryApiService.RoundForServer(target); // сервер хранит остаток с 2 знаками (как у списания)
                    if (target < 0)
                    {
                        problems.Add(Tr.T($"«{name}»: после отмены остаток был бы {ProductActions.Qty(target)} (сейчас {ProductActions.Qty(current)}, акт менял на {ProductActions.Qty(delta)}).",
                            $"«{name}»: жокко чыгаргандан кийин калдык {ProductActions.Qty(target)} болмок (азыр {ProductActions.Qty(current)}, акт {ProductActions.Qty(delta)} өзгөрткөн).",
                            $"“{name}”: after cancelling the stock would be {ProductActions.Qty(target)} (now {ProductActions.Qty(current)}, the document changed it by {ProductActions.Qty(delta)}).",
                            $"«{name}»: iptalden sonra stok {ProductActions.Qty(target)} olurdu (şimdi {ProductActions.Qty(current)}, belge {ProductActions.Qty(delta)} değiştirmişti).",
                            $"«{name}»: bekor qilingach qoldiq {ProductActions.Qty(target)} bo'lardi (hozir {ProductActions.Qty(current)}, hujjat {ProductActions.Qty(delta)} ga o'zgartirgan)."));
                        continue;
                    }
                    if (Math.Abs(current - target) < 0.0005)
                        continue; // остаток уже такой, какой был бы после отмены — менять нечего
                    planLines.Add(new PlanLine(productId, name, current, delta, target));
                }
                if (planLines.Count > 0)
                    pending.Add(new PlanPart(number, planLines));
            }
            result.Add(new SourcePlan(act, chunks.Count, pending));
        }
        return new Plan(result, problems);
    }

    /// <summary>Акты для отмены, прочитанные с сервера заново (кэш сброшен), и проверка состояния: не найден, не проведён, это сама отмена, уже отменён — Error с понятным текстом.</summary>
    public sealed record Resolved(IReadOnlyList<InventoryAct> Sources, CancelIndex? Index, string? Error);

    public static async Task<Resolved> ResolveAsync(IInventoryApiService api, IReadOnlyList<string> sourceIds, CancellationToken ct = default)
    {
        InventoryApiService.InvalidateActsCache();
        var acts = await api.ListActsAsync(ct).ConfigureAwait(false);
        if (acts is null)
            return new Resolved([], null, Tr.T("Не удалось получить акты с сервера — ничего не отменено.", "Актыларды серверден алуу мүмкүн болгон жок — эч нерсе жокко чыгарылган жок.",
                "Could not get the documents from the server — nothing was cancelled.", "Belgeler sunucudan alınamadı — hiçbir şey iptal edilmedi.", "Hujjatlarni serverdan olib bo'lmadi — hech narsa bekor qilinmadi."));
        var index = new CancelIndex(acts);
        var sources = new List<InventoryAct>();
        foreach (var id in sourceIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var act = acts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
            if (act is null)
                return new Resolved([], index, NotFoundText());
            switch (index.StateOf(act))
            {
                case ActState.Reversal:
                    return new Resolved([], index, Tr.T("Это акт отмены — отменять отмену нельзя.", "Бул жокко чыгаруу акты — жокко чыгарууну жокко чыгарууга болбойт.", "This is a cancellation document — a cancellation cannot be cancelled.",
                        "Bu bir iptal belgesi — iptal iptal edilemez.", "Bu bekor qilish hujjati — bekor qilishni bekor qilib bo'lmaydi."));
                case ActState.NotApplied:
                    return new Resolved([], index, NotPostedText());
                case ActState.Cancelled:
                    continue; // 2026-12-07: ревизия из нескольких актов — после обрыва повтор дописывает остальные, уже отменённые пропускаются
            }
            sources.Add(act);
        }
        return sources.Count == 0 ? new Resolved([], index, AlreadyText()) : new Resolved(sources, index, null);
    }

    /// <summary>Итог отмены. Unknown — исход неизвестен (обрыв на «провести»): повторить, касса проверит прошлый документ. Partial — часть частей проведена.</summary>
    public sealed record Result(bool Ok, string Message, int Lines = 0, bool Unknown = false, bool Partial = false);

    /// <summary>Подмена проверки роли в тестах (в программе — владелец или администратор из профиля).</summary>
    public static Func<bool>? AllowedOverride { get; set; }

    public static bool IsAllowed => (AllowedOverride ?? EmployeeAccessGate.CurrentUserIsOwnerOrAdmin)();

    private sealed record PendingPart(string SessionId, long Tick);

    private static readonly Dictionary<string, PendingPart> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Забыть незавершённые документы (для тестов и смены компании).</summary>
    public static void Reset() => Pending.Clear();

    private static string Key(string actId, int part) => actId + "#" + part;

    /// <summary>2026-12-07: отмена самим сервером. null — сервер не умеет (идти прежним путём). Повтор после обрыва безопасен: сервер отвечает replayed и остатки не трогает.</summary>
    private static async Task<Result?> VoidOnServerAsync(IInventoryApiService api, IReadOnlyList<InventoryAct> sources, string reason, string? actor, CancellationToken ct)
    {
        var ids = string.Join(",", sources.Select(s => s.Id));
        var done = 0;
        var lines = 0;
        var replayed = 0;
        foreach (var act in sources)
        {
            InventoryVoidResult? answer;
            try
            {
                answer = await api.VoidSessionAsync(act.Id, reason, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Отмена акта {act.Id} на сервере: {ex.GetType().Name}: {ex.Message}", "WARNING");
                var code = ServerErrorCodes.Code(ex);
                if (code == "void_window_expired")
                    return Progress(Fail(WindowExpiredText()), done, sources.Count);
                if (code == "inventory_not_applied")
                    return Progress(Fail(NotPostedText()), done, sources.Count);
                if (ex is ApiException { StatusCode: 403 })
                    return Progress(Fail(Denied()), done, sources.Count);
                if (ex is OperationCanceledException || PendingIdempotencyKey.IsOutcomeUnknown(ex))
                    return Progress(new Result(false, Tr.T("Связь с сервером прервалась — неизвестно, прошла ли отмена. Нажмите «Отменить акт» ещё раз: сервер не вернёт остатки второй раз.",
                        "Сервер менен байланыш үзүлдү — жокко чыгаруу өттүбү, белгисиз. «Актыны жокко чыгаруу» баскычын дагы бир жолу басыңыз: сервер калдыкты эки жолу кайтарбайт.",
                        "The connection was lost — it is unknown whether the cancellation went through. Press “Cancel document” again: the server will not restore stock twice.",
                        "Sunucu bağlantısı koptu — iptalin geçip geçmediği bilinmiyor. «Belgeyi iptal et»e tekrar basın: sunucu stoğu iki kez geri vermez.",
                        "Server bilan aloqa uzildi — bekor qilish o'tgani noma'lum. «Hujjatni bekor qilish»ni yana bosing: server qoldiqni ikki marta qaytarmaydi."), lines, Unknown: true), done, sources.Count);
                return Progress(Fail(Tr.T("Акт не отменён: ", "Акт жокко чыгарылган жок: ", "The document was not cancelled: ", "Belge iptal edilmedi: ", "Hujjat bekor qilinmadi: ") + ServerOutageMonitor.FriendlyError(ex, showServerText: true)), done, sources.Count);
            }

            if (answer is null)
                return done == 0 ? null : Progress(Fail(NotFoundText()), done, sources.Count);
            done++;
            var changed = answer.RevertedProductIds.Count > 0 ? answer.RevertedProductIds : ReversibleLines(act).Select(l => l.ProductId).ToList();
            if (answer.Replayed)
                replayed++;
            else
                lines += changed.Count;
            // Новый остаток знает только сервер (продажи после акта сохраняются) — перечитываем.
            foreach (var productId in changed)
                StockSyncService.ScheduleStockReread(productId, TimeSpan.Zero);
        }

        PosLogger.Log($"Отмена акта {ids}: проведена сервером ({actor}), строк {lines}, уже отменённых {replayed}, причина «{reason}».", "SECURITY");
        if (replayed == done)
            return new Result(true, Tr.T("Акт уже был отменён — остатки второй раз не менялись.", "Акт мурда эле жокко чыгарылган — калдыктар экинчи жолу өзгөргөн жок.",
                "The document was already cancelled — stock was not changed again.", "Belge zaten iptal edilmişti — stok ikinci kez değişmedi.", "Hujjat avval bekor qilingan — qoldiqlar ikkinchi marta o'zgarmadi."));
        return new Result(true, CancelledText(lines), lines);
    }

    private static string CancelledText(int lines) => Tr.T($"Акт отменён: возвращено товаров {lines}.", $"Акт жокко чыгарылды: кайтарылган товар {lines}.", $"Document cancelled: {lines} products restored.",
        $"Belge iptal edildi: {lines} ürün geri verildi.", $"Hujjat bekor qilindi: {lines} mahsulot qaytarildi.");

    /// <summary>2026-12-07: сервер отменяет акт не позже 7 суток после проведения.</summary>
    public static string WindowExpiredText() => Tr.T("Прошло больше 7 суток после проведения — этот акт сервер уже не отменяет. Исправьте остатки новой ревизией.",
        "Өткөрүлгөндөн бери 7 суткадан ашты — сервер бул актыны жокко чыгарбайт. Калдыктарды жаңы ревизия менен оңдоңуз.",
        "More than 7 days have passed since posting — the server no longer cancels this document. Correct the stock with a new stocktake.",
        "İşlemeden bu yana 7 günden fazla geçti — sunucu bu belgeyi artık iptal etmiyor. Stoğu yeni bir sayımla düzeltin.",
        "O'tkazilganidan beri 7 sutkadan oshdi — server bu hujjatni endi bekor qilmaydi. Qoldiqni yangi inventarizatsiya bilan to'g'rilang.");

    private static string NotPostedText() => Tr.T("Акт не проведён — отменять нечего.", "Акт өткөрүлгөн эмес — жокко чыгара турган нерсе жок.", "The document is not posted — nothing to cancel.", "Belge işlenmemiş — iptal edilecek bir şey yok.", "Hujjat o'tkazilmagan — bekor qiladigan narsa yo'q.");

    /// <summary>Отменить акты <paramref name="sourceIds"/> (части одной ревизии — все сразу): сервером (void), а если он не умеет — обратными актами. Список актов читается с сервера заново: состояние берётся оттуда.</summary>
    public static async Task<Result> CancelAsync(IReadOnlyList<string> sourceIds, string reason, string? actor, CancellationToken ct = default)
    {
        actor ??= PosApp.CurrentUserDisplayName ?? PosApp.CurrentUserId;
        if (!IsAllowed)
        {
            PosLogger.Log($"Отмена акта {string.Join(",", sourceIds)}: отказ — {actor ?? "?"} не владелец и не администратор.", "SECURITY");
            return Fail(Denied());
        }
        var cleanReason = WriteOffAct.CleanComment(reason);
        if (cleanReason.Length == 0)
            return Fail(Tr.T("Укажите причину отмены.", "Жокко чыгаруу себебин жазыңыз.", "Enter the reason for cancelling.", "İptal nedenini yazın.", "Bekor qilish sababini kiriting."));
        if (sourceIds.Count == 0)
            return Fail(NotFoundText());
        if (ProductActions.InventoryApi is not { } api)
            return Fail(Tr.T("Учёт остатков недоступен в этом режиме.", "Бул режимде калдыкты эсепке алуу жеткиликсиз.", "Stock accounting is not available in this mode.", "Stok takibi bu modda kullanılamıyor.", "Bu rejimda qoldiq hisobi mavjud emas."));
        if (OfflineModeHelper.SellLocally)
            return Fail(Tr.T("Нет связи с сервером: акт отменяется только при связи.", "Сервер менен байланыш жок: акт байланыш болгондо гана жокко чыгарылат.",
                "No server connection: a document can be cancelled only online.", "Sunucu bağlantısı yok: belge yalnızca bağlantı varken iptal edilir.", "Server bilan aloqa yo'q: hujjat faqat aloqa borida bekor qilinadi."));
        if (!await Gate.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
            return Fail(Tr.T("Отмена уже идёт — дождитесь ответа.", "Жокко чыгаруу жүрүп жатат — жоопту күтүңүз.", "A cancellation is already in progress — wait for the answer.", "İptal zaten sürüyor — yanıtı bekleyin.", "Bekor qilish allaqachon ketmoqda — javobni kuting."));

        var done = 0;
        var total = 0;
        try
        {
            var resolved = await ResolveAsync(api, sourceIds, ct).ConfigureAwait(false);
            if (resolved.Error is { } resolveError)
                return Fail(resolveError);
            var sources = resolved.Sources;
            var index = resolved.Index!;

            // 2026-12-07: сначала отмена самим сервером. Начатую обратными актами (часть проведена или ждёт ответа) дописываем так же — иначе остаток вернулся бы дважды.
            var startedByReverse = sources.Any(a => index.StateOf(a) == ActState.PartlyCancelled || Enumerable.Range(1, PartCount(a)).Any(p => Pending.ContainsKey(Key(a.Id, p))));
            if (!startedByReverse && await VoidOnServerAsync(api, sources, cleanReason, actor, ct).ConfigureAwait(false) is { } voided)
                return voided;

            // Прошлая попытка без ответа: проведена ли — до чтения остатков, иначе вернём дважды.
            var settled = new HashSet<(string, int)>();
            foreach (var act in sources)
                for (var part = 1; part <= PartCount(act); part++)
                    if (Pending.TryGetValue(Key(act.Id, part), out var pending))
                    {
                        if (Environment.TickCount64 - pending.Tick is < 0 or >= PendingLifetimeMs)
                        {
                            Pending.Remove(Key(act.Id, part));
                            continue;
                        }
                        InventorySessionInfo? info;
                        try
                        {
                            info = await api.GetSessionAsync(pending.SessionId, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            PosLogger.Log($"Отмена акта {act.Id}: состояние прошлого документа {pending.SessionId} не получено ({ex.Message}).", "WARNING");
                            return Fail(Tr.T("Прошлая отмена осталась без ответа сервера, и проверить её сейчас не удалось. Повторите позже — чтобы не вернуть остатки дважды.",
                                "Мурунку жокко чыгарууга сервер жооп берген жок, азыр текшерүү мүмкүн болгон жок. Калдыкты эки жолу кайтарбоо үчүн кийинчерээк кайталаңыз.",
                                "The previous cancellation got no answer and could not be checked now. Retry later — to avoid restoring stock twice.",
                                "Önceki iptal yanıtsız kaldı ve şu an kontrol edilemedi. Stoğu iki kez geri vermemek için daha sonra tekrar deneyin.",
                                "Oldingi bekor qilish javobsiz qoldi va hozir tekshirib bo'lmadi. Qoldiqni ikki marta qaytarmaslik uchun keyinroq qaytaring."));
                        }
                        if (info is { IsApplied: true })
                            settled.Add((act.Id, part));
                        Pending.Remove(Key(act.Id, part));
                    }

            var stocks = await ReadStocksAsync(sources.SelectMany(ReversibleLines).Select(l => l.ProductId).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ct).ConfigureAwait(false);
            if (stocks is null)
                return Fail(Tr.T("Сервер NurCRM недоступен — остатки не получены, ничего не отменено.", "NurCRM сервери жеткиликсиз — калдыктар алынган жок, эч нерсе жокко чыгарылган жок.",
                    "The NurCRM server is unavailable — stock not received, nothing was cancelled.", "NurCRM sunucusu kullanılamıyor — stok alınamadı, hiçbir şey iptal edilmedi.", "NurCRM serveri mavjud emas — qoldiqlar olinmadi, hech narsa bekor qilinmadi."));

            var plan = BuildPlan(sources, index, stocks, settled);
            if (plan.Problems.Count > 0)
            {
                PosLogger.Log($"Отмена акта {string.Join(",", sources.Select(s => s.Id))}: не проведена — {plan.Problems.Count} строк ушло бы в минус ({actor}).", "SECURITY");
                return Fail(string.Join("\n", plan.Problems.Take(8)) + (plan.Problems.Count > 8 ? "\n…" : "") + "\n"
                    + Tr.T("Отмена не проведена: часть товара уже продана или списана. Поправьте остатки и повторите либо отмените на сайте.",
                        "Жокко чыгаруу өткөрүлгөн жок: товардын бир бөлүгү сатылып же чыгарылып кетти. Калдыктарды оңдоп кайталаңыз же сайтта жокко чыгарыңыз.",
                        "Cancellation was not posted: part of the goods has already been sold or written off. Fix the stock and retry, or cancel on the website.",
                        "İptal işlenmedi: ürünün bir kısmı satıldı veya düşüldü. Stoğu düzeltip tekrar deneyin ya da sitede iptal edin.",
                        "Bekor qilish o'tkazilmadi: tovarning bir qismi sotilgan yoki chiqarilgan. Qoldiqni to'g'rilab qaytaring yoki saytda bekor qiling."));
            }
            total = plan.Sources.Sum(s => s.Pending.Count);
            if (total == 0)
                return Fail(Tr.T("Отменять нечего: остатки уже такие, какими были бы после отмены.", "Жокко чыгара турган нерсе жок: калдыктар жокко чыгаргандан кийинкидей эле.",
                    "Nothing to cancel: the stock is already what it would be after the cancellation.", "İptal edilecek bir şey yok: stok zaten iptalden sonraki gibi.", "Bekor qiladigan narsa yo'q: qoldiq allaqachon bekor qilingandan keyingidek."));

            PosLogger.Log($"Отмена акта {string.Join(",", sources.Select(s => s.Id))}: начата ({actor}), строк {plan.LineCount}, причина «{cleanReason}».", "SECURITY");
            var lines = 0;
            foreach (var sp in plan.Sources)
                foreach (var planPart in sp.Pending)
                {
                    var key = Key(sp.Act.Id, planPart.Number);
                    string? sessionId = null;
                    // 2026-12-07 (аудит 07.12, дыра №5): документ отмены ставит АБСОЛЮТНЫЙ остаток (прочитанный − разница акта), поэтому продажа на другой кассе между чтением остатка и «провести» затёрлась бы.
                    // Окно сжимаем: остатки части перечитываются сразу перед созданием документа и сверяются с теми, по которым считали; изменились — цель пересчитывается, ушла бы в минус — отказ с понятным текстом.
                    // Остаточный риск: между этим чтением и проведением на сервере (доли секунды) продажа всё ещё может пройти — сервер ставит остаток по документу, а не прибавляет разницу.
                    var freshStocks = await ReadStocksAsync(planPart.Lines.Select(l => l.ProductId).ToList(), ct).ConfigureAwait(false);
                    if (freshStocks is null)
                        return Progress(Fail(Tr.T("Не удалось перечитать остатки перед проведением — отмена не проведена, чтобы не затереть продажу на другой кассе. Повторите.",
                            "Өткөрүүдөн мурун калдыктарды кайра окуу мүмкүн болгон жок — башка кассадагы сатууну өчүрбөө үчүн жокко чыгаруу өткөрүлгөн жок. Кайталаңыз.",
                            "Could not re-read the stock before posting — the cancellation was not posted, so a sale at another till is not overwritten. Retry.",
                            "Stoklar işlemeden önce yeniden okunamadı — başka kasadaki satış ezilmesin diye iptal işlenmedi. Tekrar deneyin.",
                            "Qoldiqlarni o'tkazishdan oldin qayta o'qib bo'lmadi — boshqa kassadagi sotuv o'chib ketmasligi uchun bekor qilish o'tkazilmadi. Qayta urining.")), done, total);
                    var (partLines, changed) = Recheck(planPart.Lines, freshStocks);
                    if (changed.Count > 0)
                    {
                        PosLogger.Log($"Отмена акта {sp.Act.Id}: остаток изменился при проведении, часть {planPart.Number} не проведена ({changed.Count}).", "SECURITY");
                        return Progress(Fail(string.Join("\n", changed.Take(8)) + "\n" + Tr.T("Остаток изменился, пока шла отмена (продажа или списание на другой кассе) — часть не проведена. Повторите отмену.",
                            "Жокко чыгаруу жүрүп жатканда калдык өзгөрдү (башка кассада сатуу же чыгаруу) — бөлүк өткөрүлгөн жок. Жокко чыгарууну кайталаңыз.",
                            "The stock changed while the cancellation was running (a sale or write-off at another till) — the part was not posted. Retry the cancellation.",
                            "İptal sürerken stok değişti (başka kasada satış veya düşüm) — bölüm işlenmedi. İptali tekrarlayın.",
                            "Bekor qilish davomida qoldiq o'zgardi (boshqa kassada sotuv yoki chiqarish) — qism o'tkazilmadi. Bekor qilishni qaytaring.")), done, total);
                    }
                    if (partLines.Count == 0)
                        continue; // свежий остаток уже такой, какой был бы после отмены
                    var part = new PlanPart(planPart.Number, partLines);
                    try
                    {
                        sessionId = await api.CreateSessionAsync(ReverseNote(sp.Act.Id, part.Number, sp.Parts, cleanReason),
                            part.Lines.Select(l => new InventorySessionItem(l.ProductId, l.Target)).ToList(), ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(sessionId))
                            return Progress(Fail(Tr.T("Сервер не создал документ отмены.", "Сервер жокко чыгаруу документин түзгөн жок.", "The server didn't create the cancellation document.", "Sunucu iptal belgesini oluşturmadı.", "Server bekor qilish hujjatini yaratmadi.")), done, total);
                        Pending[key] = new PendingPart(sessionId, Environment.TickCount64);
                        await api.ApplySessionAsync(sessionId, allowNegative: false, CancellationToken.None).ConfigureAwait(false);
                        Pending.Remove(key);
                        done++;
                        lines += part.Lines.Count;
                        foreach (var line in part.Lines)
                            ApplyToTile(line);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        PosLogger.Log($"Отмена акта {sp.Act.Id}: сбой {ex.GetType().Name}: {ex.Message}"
                                      + (string.IsNullOrWhiteSpace(sessionId) ? "." : $"; черновик {sessionId} мог остаться непроведённым — проверьте его на NurCRM."), "WARNING");
                        InventoryApiService.InvalidateActsCache();
                        if (!string.IsNullOrWhiteSpace(sessionId))
                        {
                            if (ex is OperationCanceledException || PendingIdempotencyKey.IsOutcomeUnknown(ex))
                                return Progress(new Result(false, Tr.T("Связь с сервером прервалась — неизвестно, прошла ли отмена. Нажмите «Отменить акт» ещё раз: касса сначала проверит прошлый документ и не вернёт остатки второй раз.",
                                    "Сервер менен байланыш үзүлдү — жокко чыгаруу өттүбү, белгисиз. «Актыны жокко чыгаруу» баскычын дагы бир жолу басыңыз: касса адегенде мурунку документти текшерет жана калдыкты эки жолу кайтарбайт.",
                                    "The connection was lost — it is unknown whether the cancellation went through. Press “Cancel document” again: the till will first check the previous document and will not restore stock twice.",
                                    "Sunucu bağlantısı koptu — iptalin geçip geçmediği bilinmiyor. «Belgeyi iptal et»e tekrar basın: kasa önce önceki belgeyi kontrol eder ve stoğu iki kez geri vermez.",
                                    "Server bilan aloqa uzildi — bekor qilish o'tgani noma'lum. «Hujjatni bekor qilish»ni yana bosing: kassa avval oldingi hujjatni tekshiradi va qoldiqni ikki marta qaytarmaydi."), lines, Unknown: true), done, total);
                            Pending.Remove(key); // определённый отказ сервера — повтор создаст новый документ
                        }
                        return Progress(Fail(Tr.T("Акт не отменён: ", "Акт жокко чыгарылган жок: ", "The document was not cancelled: ", "Belge iptal edilmedi: ", "Hujjat bekor qilinmadi: ") + ServerOutageMonitor.FriendlyError(ex, showServerText: true)), done, total);
                    }
                }

            InventoryApiService.InvalidateActsCache();
            PosLogger.Log($"Отмена акта {string.Join(",", sources.Select(s => s.Id))}: проведена ({actor}), строк {lines}, причина «{cleanReason}».", "SECURITY");
            return new Result(true, CancelledText(lines), lines);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отмена акта: сбой {ex.GetType().Name}: {ex.Message}", "WARNING");
            return Fail(Tr.T("Акт не отменён: ", "Акт жокко чыгарылган жок: ", "The document was not cancelled: ", "Belge iptal edilmedi: ", "Hujjat bekor qilinmadi: ") + ServerOutageMonitor.FriendlyError(ex, showServerText: true));
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Часть частей проведена, остальные нет — сказать об этом, чтобы повтор был осознанным.</summary>
    private static Result Progress(Result failed, int done, int total)
    {
        if (done == 0)
            return failed;
        var extra = Tr.T($"Отмена проведена частично ({done} из {total} частей) — нажмите «Отменить акт» ещё раз, продолжится с оставшихся.",
            $"Жокко чыгаруу жарым-жартылай өттү ({done} / {total} бөлүк) — «Актыны жокко чыгаруу» баскычын дагы бир жолу басыңыз, калганынан улантылат.",
            $"The cancellation is partly done ({done} of {total} parts) — press “Cancel document” again to continue with the rest.",
            $"İptal kısmen yapıldı ({done} / {total} parça) — kalanlarla devam etmek için «Belgeyi iptal et»e tekrar basın.",
            $"Bekor qilish qisman bajarildi ({done} / {total} qism) — qolganidan davom etish uchun «Hujjatni bekor qilish»ni yana bosing.");
        return failed with { Message = failed.Message + "\n" + extra, Partial = true };
    }

    /// <summary>2026-12-07 (аудит 07.12, дыра №5): сверка строк части со свежим остатком. Остаток не изменился — строка как была; изменился — цель пересчитывается от нового остатка
    /// (если уже равна цели — строка не нужна), а уходящая в минус даёт текст отказа в <c>Changed</c>.</summary>
    public static (List<PlanLine> Lines, List<string> Changed) Recheck(IReadOnlyList<PlanLine> lines, IReadOnlyDictionary<string, double> fresh)
    {
        var result = new List<PlanLine>();
        var changed = new List<string>();
        foreach (var line in lines)
        {
            if (!fresh.TryGetValue(line.ProductId, out var now) || Math.Abs(now - line.Current) < 0.0005)
            {
                result.Add(line);
                continue;
            }
            var target = Math.Round(now - line.Delta, 3);
            if (target >= 0 && InventoryApiService.RoundingNote(target) is not null)
                target = InventoryApiService.RoundForServer(target);
            if (target < 0)
            {
                changed.Add(Tr.T($"«{line.Name}»: остаток изменился ({ProductActions.Qty(line.Current)} → {ProductActions.Qty(now)}), после отмены было бы {ProductActions.Qty(target)}.",
                    $"«{line.Name}»: калдык өзгөрдү ({ProductActions.Qty(line.Current)} → {ProductActions.Qty(now)}), жокко чыгаргандан кийин {ProductActions.Qty(target)} болмок.",
                    $"“{line.Name}”: the stock changed ({ProductActions.Qty(line.Current)} → {ProductActions.Qty(now)}), after cancelling it would be {ProductActions.Qty(target)}.",
                    $"«{line.Name}»: stok değişti ({ProductActions.Qty(line.Current)} → {ProductActions.Qty(now)}), iptalden sonra {ProductActions.Qty(target)} olurdu.",
                    $"«{line.Name}»: qoldiq o'zgardi ({ProductActions.Qty(line.Current)} → {ProductActions.Qty(now)}), bekor qilingach {ProductActions.Qty(target)} bo'lardi."));
                continue;
            }
            if (Math.Abs(now - target) < 0.0005)
                continue;
            result.Add(new PlanLine(line.ProductId, line.Name, now, line.Delta, target));
        }
        return (result, changed);
    }

    /// <summary>Остаток возвращён на сервере — касса показывает его сразу (плитка и кэш); товара нет в каталоге — перечитаем остаток с сервера.</summary>
    private static void ApplyToTile(PlanLine line)
    {
        try
        {
            if (ProductActions.Find(line.ProductId) is { } product)
            {
                StockSyncService.ApplyQuantityToTileOnUi(product, line.Target, product.MustWeigh);
                CatalogCacheService.PersistProductStock(product.Id, line.Target, product.MustWeigh);
            }
            else
                StockSyncService.ScheduleStockReread(line.ProductId, TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отмена акта: остаток «{line.Name}» в кассе не обновлён ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Свежие остатки с сервера (не из кэша), не больше 4 запросов сразу; null — хотя бы один не получен.</summary>
    private static async Task<Dictionary<string, double>?> ReadStocksAsync(IReadOnlyList<string> productIds, CancellationToken ct)
    {
        using var slots = new SemaphoreSlim(4);
        var tasks = productIds.Select(async id =>
        {
            await slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var detail = await PosApp.CatalogApi.ProductsDetailAsync(id, ct).ConfigureAwait(false);
                return detail is { } el ? StockSyncService.ResolveStockQuantity(el, ProductActions.Find(id)?.MustWeigh ?? false) : (double?)null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Отмена акта: остаток товара {id} не получен ({ex.Message}).", "WARNING");
                return null;
            }
            finally
            {
                slots.Release();
            }
        }).ToList();
        var found = await Task.WhenAll(tasks).ConfigureAwait(false);
        if (found.Any(s => s is null))
            return null;
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < productIds.Count; i++)
            map[productIds[i]] = found[i]!.Value;
        return map;
    }

    public static string Denied() => Tr.T("Отменять проведённые акты может только владелец или администратор.", "Өткөрүлгөн актыларды ээси же администратор гана жокко чыгара алат.",
        "Only the owner or an administrator can cancel posted documents.", "İşlenmiş belgeleri yalnızca sahip veya yönetici iptal edebilir.", "O'tkazilgan hujjatlarni faqat egasi yoki administrator bekor qila oladi.");

    public static string AlreadyText() => Tr.T("Акт уже отменён.", "Акт мурунтан эле жокко чыгарылган.", "The document is already cancelled.", "Belge zaten iptal edilmiş.", "Hujjat allaqachon bekor qilingan.");

    public static string NotFoundText() => Tr.T("Акт не найден на сервере — обновите список и повторите.", "Акт серверден табылган жок — тизмени жаңыртып кайталаңыз.",
        "The document was not found on the server — refresh the list and retry.", "Belge sunucuda bulunamadı — listeyi yenileyip tekrar deneyin.", "Hujjat serverda topilmadi — ro'yxatni yangilab qaytaring.");

    private static Result Fail(string message) => new(false, message);
}
