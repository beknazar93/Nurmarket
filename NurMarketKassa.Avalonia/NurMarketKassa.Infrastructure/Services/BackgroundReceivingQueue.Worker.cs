using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.Services;

// 2026-10-25, ТЗ «оприходование в фоне» (Q1), раздел 4.3: воркер очереди. Задачи строго по одной и по порядку создания (порядок операций
// над одним товаром сохраняется): пока старейшая активная задача ждёт повтор, следующие ждут её.

public sealed partial class BackgroundReceivingQueue
{
    private void EnsureWorker()
    {
        lock (_sync)
        {
            if (!_subscribed)
            {
                _subscribed = true;
                // Связь вернулась — повторять сразу, не дожидаясь расписания ожидания связи.
                ServerOutageMonitor.StateChanged += (_, _) => Wake();
                // 2026-11-06: офлайн-приход — связь вернулась: задачи, ждавшие по «нарастающей паузе» (нет ответа сервера), пробуем сразу, а не через 5 минут.
                ServerOutageMonitor.Recovered += () =>
                {
                    ExpediteWaiting();
                    Wake();
                };
            }
            if (_worker is { IsCompleted: false } || _closed)
                return;
            _stop = new CancellationTokenSource();
            var stop = _stop.Token;
            _worker = Task.Run(() => WorkerLoopAsync(stop));
        }
    }

    private async Task WorkerLoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var wake = WakeTask();
                ReceivingJob? job;
                TimeSpan? wait = null;
                lock (_sync)
                    job = PickNextLocked(out wait);
                if (job is null)
                {
                    await Task.WhenAny(wake, Task.Delay(wait ?? TimeSpan.FromMinutes(1), stop)).ConfigureAwait(false);
                    continue;
                }

                if (!ServerReady())
                {
                    // Авария сервера / нет входа / офлайн-режим: попытки НЕ расходуются, ждём связь.
                    SetWaitingForServer(job, true);
                    await Task.WhenAny(wake, Task.Delay(ServerPoll, stop)).ConfigureAwait(false);
                    continue;
                }

                await RunAttemptGuardedAsync(job, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Приход в фоне: сбой цикла очереди ({ex.GetType().Name}: {ex.Message}).", "ERROR");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>2026-11-06 (жалоба «при приёмке очередь сбивается»): порядок очереди — порядок записи задач в список (FIFO: _jobs только дописывается и читается с диска в том же порядке),
    /// а не сортировка по CreatedAt: часы ПК (перевод времени, ручная правка) могли поменять местами задачи, созданные в одну секунду или после правки часов.
    /// Первая активная задача блокирует следующие, пока она в повторе (порядок не перескакивает).</summary>
    public static ReceivingJob? OldestActive(IEnumerable<ReceivingJob> jobs, Func<ReceivingJob, bool> own) => jobs.FirstOrDefault(j => j.IsActive && own(j));

    /// <summary>Старейшая активная задача текущей компании; если она ждёт повтора — null и сколько ждать.</summary>
    private ReceivingJob? PickNextLocked(out TimeSpan? wait)
    {
        wait = null;
        if (_closed)
            return null;
        var company = CurrentCompany;
        var job = OldestActive(_jobs, j => SameCompany(j.CompanyId, company));
        if (job is null)
            return null;
        if (job.Status == ReceivingJobStatus.RetryWait && job.NextAttemptAt is { } at && at > DateTime.UtcNow)
        {
            wait = at - DateTime.UtcNow;
            return null;
        }
        return job;
    }

    /// <summary>2026-11-06: связь вернулась — пауза повтора у задач, ждавших связь, снимается (повтор сразу).</summary>
    internal void ExpediteWaiting()
    {
        var any = false;
        lock (_sync)
        {
            foreach (var j in _jobs.Where(j => j.Status == ReceivingJobStatus.RetryWait && j.WaitingForServer && j.NextAttemptAt is not null))
            {
                j.NextAttemptAt = null;
                any = true;
            }
            if (any)
                Save();
        }
        if (any)
            PosLogger.Log("Приход в фоне: связь с сервером вернулась — ждущие приходы отправляются сразу.", "STOCK");
    }

    private bool ServerReady()
    {
        if (ServerOutageMonitor.IsOutage || OfflineModeHelper.SellLocally)
            return false;
        var api = Api;
        return api is null || !string.IsNullOrEmpty(api.AccessToken);
    }

    private void SetWaitingForServer(ReceivingJob job, bool waiting)
    {
        bool changed;
        lock (_sync)
        {
            changed = job.Status != ReceivingJobStatus.RetryWait || job.WaitingForServer != waiting;
            if (!changed)
                return;
            job.Status = ReceivingJobStatus.RetryWait;
            job.WaitingForServer = waiting;
            job.NextAttemptAt = null;
            Save();
        }
        RaiseChanged(job);
    }

    private void Update(ReceivingJob job, Action<ReceivingJob> change)
    {
        lock (_sync)
        {
            change(job);
            Save();
        }
        RaiseChanged(job);
    }

    // ------------------------------------------------------------------ одна попытка

    /// <summary>2026-12-16 (случай клиента из России: приход «Отправляется…» 3 ч 35 мин при страховке попытки 20 мин): одна идущая попытка воркера.
    /// <see cref="Token"/> — срок попытки (<see cref="AttemptTimeout"/> от начала, плюс остановка программы); <see cref="Abandoned"/> — сторож её бросил: её поздние результаты отбрасываются.</summary>
    private sealed class AttemptGuard(string jobId, DateTime startedUtc, CancellationToken token)
    {
        public string JobId { get; } = jobId;
        public DateTime StartedUtc { get; } = startedUtc;
        public CancellationToken Token { get; } = token;
        public volatile bool Abandoned;
        /// <summary>Замок файла очереди этой попытки: брошенная попытка его отдаёт, иначе новая ждала бы его вечно (тот же процесс, FileShare.None).</summary>
        public volatile IDisposable? FileLock;
    }

    /// <summary>Сторож попытки: воркер не ждёт её дольше <see cref="AttemptTimeout"/> + <see cref="AttemptGrace"/>. Токен отменяется по сроку и доходит до всех запросов
    /// (PostAsync, подготовка, шаг после прихода); зависло что-то, что токен не видит, — попытка объявляется брошенной (<see cref="AbandonAttempt"/>), задача уходит на сверку с сервером,
    /// очередь идёт дальше. Попытка дольше <see cref="SlowAttemptAfter"/> — строка в журнал (задача, сколько идёт, на каком шаге).</summary>
    private async Task RunAttemptGuardedAsync(ReceivingJob job, CancellationToken stop)
    {
        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        attemptCts.CancelAfter(AttemptTimeout);
        var guard = new AttemptGuard(job.Id, DateTime.UtcNow, attemptCts.Token);
        // Task.Run: синхронная часть попытки (файл замка, запись очереди) не должна держать сам воркер — иначе сторож до WaitAsync не дойдёт.
        var task = Task.Run(() => RunAttemptAsync(job, stop, guard));
        var nextSlowLog = SlowAttemptAfter;
        while (true)
        {
            var elapsed = DateTime.UtcNow - guard.StartedUtc;
            var left = AttemptTimeout + AttemptGrace - elapsed;
            if (left <= TimeSpan.Zero)
                break;
            var toLog = nextSlowLog - elapsed;
            var wait = toLog > TimeSpan.Zero && toLog < left ? toLog : left;
            try
            {
                await task.WaitAsync(wait, stop).ConfigureAwait(false);
                return;
            }
            catch (TimeoutException) when (!task.IsCompleted)
            {
            }
            elapsed = DateTime.UtcNow - guard.StartedUtc;
            if (elapsed >= nextSlowLog)
            {
                PosLogger.Log($"Приход в фоне: задача {job.Id} идёт уже {elapsed.TotalMinutes:0.0} мин — {DescribeStep(job)}.", "WARNING");
                nextSlowLog = elapsed + SlowLogEvery;
            }
        }

        // Срок вышел и запас кончился, а попытка не вернулась: что-то не увидело токен.
        guard.Abandoned = true;
        try { attemptCts.Cancel(); } catch (ObjectDisposedException) { }
        AbandonAttempt(job, guard);
        ObserveAbandoned(task, job.Id, guard);
    }

    /// <summary>Брошенная попытка: задача переходит в «ждёт связь» с короткой паузой и при следующем проходе СНАЧАЛА сверяется с сервером — так же, как после аварийного выхода
    /// (состояние прихода «исход неизвестен» уже на диске: журнал идемпотентности по ключу, поиск прихода в списке, чтение остатка перед PATCH, поиск созданного товара по штрихкоду);
    /// повтор вслепую невозможен. Состояние задачи заменяется копией: зависшая попытка, если проснётся, пишет только в старое. Замок файла отдаётся.</summary>
    private void AbandonAttempt(ReceivingJob job, AttemptGuard guard)
    {
        var step = DescribeStep(job);
        lock (_sync)
        {
            job.State = ReceivingPostState.FromJson(job.State.ToJson());
            job.Attempts = Math.Min(job.Attempts + 1, MaxRetries); // как у «нет ответа»: приход не убивается, пауза растёт
            job.Status = ReceivingJobStatus.RetryWait;
            job.WaitingForServer = true;
            job.NextAttemptAt = DateTime.UtcNow + RetryDelays[Math.Min(Math.Max(job.Attempts - 1, 0), RetryDelays.Length - 1)];
            job.LastError = ReceivingJob.SlowLinkText;
            job.AttemptStartedAt = null;
            Save();
        }
        try { guard.FileLock?.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        RaiseChanged(job);
        PosLogger.Log($"Приход в фоне: задача {job.Id} — попытка не вернулась за {(DateTime.UtcNow - guard.StartedUtc).TotalMinutes:0.0} мин (срок {AttemptTimeout.TotalMinutes:0.#} + запас {AttemptGrace.TotalMinutes:0.#}) — {step}. "
                      + "Попытка брошена, её поздний результат отбрасывается; задача сверится с сервером перед повтором (второй приход не создаётся), очередь идёт дальше.", "WARNING");
        Wake();
    }

    /// <summary>Брошенная попытка когда-нибудь закончится (или упадёт) — пишем это в журнал, чтобы исключение не пропало.</summary>
    private static void ObserveAbandoned(Task task, string jobId, AttemptGuard guard) =>
        task.ContinueWith(t =>
        {
            var lived = (DateTime.UtcNow - guard.StartedUtc).TotalMinutes;
            if (t.IsFaulted)
                PosLogger.Log($"Приход в фоне: брошенная попытка задачи {jobId} закончилась ошибкой через {lived:0.0} мин ({t.Exception?.GetBaseException().GetType().Name}: {t.Exception?.GetBaseException().Message}); результат отброшен.", "WARNING");
            else
                PosLogger.Log($"Приход в фоне: брошенная попытка задачи {jobId} закончилась через {lived:0.0} мин; результат отброшен — задача сверяется с сервером.", "STOCK");
        }, TaskScheduler.Default);

    /// <summary>Где сейчас попытка: шаг (создание товара, отправка прихода, PATCH цены строки…), документ прихода, сколько строк принято. Для журнала.</summary>
    private string DescribeStep(ReceivingJob job)
    {
        try
        {
            lock (_sync)
            {
                var st = job.State;
                var posted = job.Lines.Count(l => l.Outcome == ReceivingLineOutcome.Posted);
                var open = job.Lines.Count(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown);
                string step;
                ReceivingReceiptOutcome receipt;
                int patches;
                double stepSeconds;
                lock (st.Gate)
                {
                    step = string.IsNullOrWhiteSpace(st.Step) ? "—" : st.Step!;
                    stepSeconds = st.StepSinceUtc is { } since ? (DateTime.UtcNow - since).TotalSeconds : 0;
                    receipt = st.ReceiptOutcome;
                    patches = st.StockPatches.Count;
                }
                return $"шаг «{step}» (на нём {stepSeconds:0} с), документ прихода: {receipt}, строк принято {posted} из {job.Lines.Count} (ждут {open}), записей остатка без ответа {patches}, статус {job.Status}";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return "шаг неизвестен (" + ex.GetType().Name + ")";
        }
    }

    private async Task RunAttemptAsync(ReceivingJob job, CancellationToken stop, AttemptGuard guard)
    {
        var fileLock = await AcquireFileLockAsync(stop).ConfigureAwait(false);
        guard.FileLock = fileLock;
        try
        {
            if (fileLock is null)
            {
                // Замок держит другая копия программы на этом ПК — не мешаем ей; подождём.
                Update(job, j => { j.Status = ReceivingJobStatus.RetryWait; j.WaitingForServer = false; j.NextAttemptAt = DateTime.UtcNow.AddSeconds(30); });
                return;
            }

            SyncOutcomesFromState(job);
            bool needReceive;
            lock (_sync)
                needReceive = job.Lines.Any(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown) || NeedsPostSteps(job);
            if (needReceive)
                await ReceiveAsync(job, stop, guard).ConfigureAwait(false);
            else
                await FinishAsync(job, stop, guard).ConfigureAwait(false);
        }
        finally
        {
            fileLock?.Dispose();
        }
    }

    /// <summary>2026-11-06: приход от поставщика создан, но шаги после него (PATCH цен/себестоимости, возврат цены) прервала сеть — нужно только их доделать.</summary>
    private static bool NeedsPostSteps(ReceivingJob job) =>
        job.Supplier is not null && job.State.PostStepsPending && job.State.ReceiptOutcome == ReceivingReceiptOutcome.Posted
        && job.Lines.Any(l => l.Outcome == ReceivingLineOutcome.Posted);

    /// <summary>Строки, которые состояние задачи уже знает как принятые/отклонённые, а строка задачи ещё нет (перезапуск посреди попытки):
    /// заново их не отправляем — иначе без поставщика остаток прибавится дважды.</summary>
    private void SyncOutcomesFromState(ReceivingJob job)
    {
        var st = job.State;
        lock (_sync)
        {
            var changed = false;
            foreach (var l in job.Lines.Where(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown))
            {
                string? o;
                lock (st.Gate)
                    o = st.LineOutcome.TryGetValue(l.Key, out var v) ? v : null;
                if (o is ReceivingLineOutcome.Posted)
                {
                    l.Outcome = ReceivingLineOutcome.Posted;
                    changed = true;
                    bool variantsLost;
                    lock (st.Gate)
                        variantsLost = l.VariantQuantities is { Count: > 0 } && !st.VariantsDone.Contains(l.Key);
                    if (variantsLost)
                        AddError(job, Tr.T($"{l.ProductName}: товар принят, но остатки размеров могли не обновиться — проверьте в «Размеры и цвета».",
                            $"{l.ProductName}: товар кабыл алынды, бирок өлчөмдөрдүн калдыгы жаңырбай калышы мүмкүн — «Өлчөмдөр жана түстөр» бөлүмүн текшериңиз.",
                            $"{l.ProductName}: received, but the size stock may not have been updated — check “Sizes and colors”.",
                            $"{l.ProductName}: kabul edildi ancak beden stokları güncellenmemiş olabilir — «Bedenler ve renkler»i kontrol edin.",
                            $"{l.ProductName}: qabul qilindi, lekin o'lchamlar qoldig'i yangilanmagan bo'lishi mumkin — «O'lchamlar va ranglar»ni tekshiring."));
                }
                else if (o is ReceivingLineOutcome.Check)
                {
                    l.Outcome = ReceivingLineOutcome.Check;
                    changed = true;
                }
            }
            // 2026-12-16: задача, сохранённая до исправления (документ проведён, строки без товара висят «ждёт»), освобождается сразу при следующем проходе.
            if (SettleLeftOutLines(job))
                changed = true;
            if (changed)
                Save();
        }
    }

    /// <summary>2026-12-16 (приход 821, «Отправляется» часами: 13 строк из 15 проведены, две — нет): документ прихода проведён, а строка в него не вошла (новый товар не создан / ошибка строки / строка выпала при подготовке).
    /// Раньше она оставалась «ждёт»/«неизвестно», задача повторяла попытки и держала всю очередь (следующий приход ждал). Теперь строка — «нужна проверка» с понятной причиной, остаток НЕ прибавлен, документ второй раз НЕ уходит;
    /// кассир вернёт строку в приёмку кнопкой и проведёт отдельным приходом. Вызывать под lock (_sync). true — что-то изменилось.</summary>
    private static bool SettleLeftOutLines(ReceivingJob job)
    {
        var st = job.State;
        if (job.Supplier is null || st.ReceiptOutcome != ReceivingReceiptOutcome.Posted)
            return false;
        var changed = false;
        foreach (var l in job.Lines)
        {
            if (l.Outcome is not (ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown))
                continue;
            var hasProduct = !string.IsNullOrWhiteSpace(l.ProductId);
            if (!st.IsLeftOut(l.Key, hasProduct))
                continue;
            var n = l.ProductName;
            var why = hasProduct
                ? Tr.T($"{n}: строка не вошла в проведённый приход (ошибка строки) — остаток не прибавлен. Верните строку в приёмку и проведите её отдельно.",
                    $"{n}: сап өткөрүлгөн кирүүгө кирген жок (сап катасы) — калдык кошулган жок. Сапты кабыл алууга кайтарып, өзүнчө өткөрүңүз.",
                    $"{n}: the line was not part of the posted delivery (line error) — stock was not added. Return the line to receiving and post it separately.",
                    $"{n}: satır işlenen mal kabulüne girmedi (satır hatası) — stok eklenmedi. Satırı mal kabule geri alıp ayrıca işleyin.",
                    $"{n}: qator o'tkazilgan kirimga kirmadi (qator xatosi) — qoldiq qo'shilmadi. Qatorni qabulga qaytarib, alohida o'tkazing.")
                : Tr.T($"{n}: товара нет на сервере (новый товар не создан) — приход проведён без этой строки, остаток не прибавлен. Верните строку в приёмку и проведите её отдельно.",
                    $"{n}: товар серверде жок (жаңы товар түзүлгөн жок) — кирүү бул сапсыз өткөрүлдү, калдык кошулган жок. Сапты кабыл алууга кайтарып, өзүнчө өткөрүңүз.",
                    $"{n}: the product is not on the server (the new product was not created) — the delivery was posted without this line, stock was not added. Return the line to receiving and post it separately.",
                    $"{n}: ürün sunucuda yok (yeni ürün oluşturulmadı) — mal kabulü bu satır olmadan işlendi, stok eklenmedi. Satırı mal kabule geri alıp ayrıca işleyin.",
                    $"{n}: mahsulot serverda yo'q (yangi mahsulot yaratilmadi) — kirim bu qatorsiz o'tkazildi, qoldiq qo'shilmadi. Qatorni qabulga qaytarib, alohida o'tkazing.");
            l.Outcome = ReceivingLineOutcome.Check;
            l.LeftOut = true;
            l.Error = why;
            lock (st.Gate)
                st.LineOutcome[l.Key] = ReceivingLineOutcome.Check;
            AddError(job, why);
            job.LastError ??= why;
            changed = true;
            PosLogger.Log($"Приход в фоне: задача {job.Id} — строка «{n}» не вошла в проведённый документ ({(hasProduct ? "ошибка строки" : "товар не создан")}), помечена «нужна проверка», очередь свободна.", "STOCK");
        }
        return changed;
    }

    private async Task ReceiveAsync(ReceivingJob job, CancellationToken stop, AttemptGuard guard)
    {
        Update(job, j =>
        {
            j.Status = ReceivingJobStatus.Sending;
            j.WaitingForServer = false;
            j.NextAttemptAt = null;
            j.LastError = null;
            j.AttemptStartedAt = guard.StartedUtc; // 2026-12-16: «идёт дольше 2 минут» считается от начала попытки
        });

        // 2026-10-26 (ТЗ «Склад — массовое добавление», М1): подготовка задачи (проверка штрихкода новых товаров на сервере) — до PostAsync.
        // Сбой подготовки — обычная неудачная попытка: те же повторы, 429/авария/нет входа попыток не тратят.
        if (!string.IsNullOrEmpty(job.Preparer))
        {
            Exception? prepFailure = null;
            job.State.Interrupted = false;
            job.State.LastStatusCode = null;
            try
            {
                await PrepareJobAsync(job, guard.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return; // выход из программы: задача остаётся «отправляется», при запуске подготовка повторится (только чтение)
            }
            catch (Exception ex)
            {
                prepFailure = ex;
                job.State.NoteFailure(ex);
                PosLogger.Log($"Приход в фоне: задача {job.Id} — подготовка оборвалась ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }
            if (prepFailure is not null)
            {
                await ApplyAttemptAsync(job, new Dictionary<ReceivingLineVm, JobLine>(ReferenceEqualityComparer.Instance),
                    new List<ReceivingLineVm>(), null, prepFailure, guard).ConfigureAwait(false);
                return;
            }
        }

        // 2026-12-16: подготовка могла зависнуть и проснуться уже после того, как сторож бросил попытку и задача пошла на новый круг, — состояние задачи теперь чужое, не трогаем его.
        if (guard.Abandoned)
            return;

        var map = new Dictionary<ReceivingLineVm, JobLine>(ReferenceEqualityComparer.Instance);
        List<ReceivingLineVm> vms;
        lock (_sync)
        {
            vms = new List<ReceivingLineVm>();
            // 2026-11-06: дозавершение — документ уже создан; в PostAsync идут и принятые строки, чтобы дописать недоделанные шаги (отправка документа пропускается).
            var resumeSteps = NeedsPostSteps(job);
            foreach (var jl in job.Lines.Where(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown || (resumeSteps && l.Outcome == ReceivingLineOutcome.Posted)))
            {
                var vm = jl.ToVm();
                map[vm] = jl;
                vms.Add(vm);
            }
        }

        var st = job.State;
        st.KeyOf = vm => map[vm].Key;
        st.StopRequested = () => stop.IsCancellationRequested;
        st.ReceiptClaimed = id =>
        {
            lock (_sync)
                return _jobs.Any(j => !ReferenceEquals(j, job) && j.ReceiptId == id);
        };
        st.Interrupted = false;
        st.LastStatusCode = null;
        st.ReceivedAt = job.ReceivedAt; // 2026-11-06: время приёма — в пометку документа и локальную историю закупок
        st.IdempotencyCheck = (key, token) => Api is { } apiClient ? IdempotencyJournal.CheckAsync(apiClient, key, token) : Task.FromResult(IdempotencyVerdict.Unknown);
        st.Parallelism =job.Source == ReceivingJobSource.Bulk ? Math.Max(1, BulkPostParallel) : 1; // 2026-10-30: части мастера загрузки идут по несколько строк сразу
        // 2026-10-30 (скорость): общая запись для параллельных строк. Изменение состояния получает номер; запись, начатая ПОСЛЕ изменения, уже содержит его —
        // другим потокам, ждавшим замок, свою запись делать не нужно (каждый поток по-прежнему возвращается только когда его изменение на диске).
        long stateSeq = 0, savedSeq = 0;
        void OnState()
        {
            var mine = Interlocked.Increment(ref stateSeq);
            lock (_sync)
            {
                if (Interlocked.Read(ref savedSeq) >= mine)
                    return;
                var upTo = Interlocked.Read(ref stateSeq);
                // ProductId созданного товара — в строку задачи до следующего запроса (после перезапуска товар не создаётся второй раз).
                foreach (var (vm, jl) in map)
                    if (!string.IsNullOrWhiteSpace(vm.ProductId) && jl.ProductId != vm.ProductId)
                        jl.ProductId = vm.ProductId;
                Save();
                Interlocked.Exchange(ref savedSeq, upTo);
            }
        }
        st.Changed += OnState;

        PurchaseReceivingService.PostResult? result = null;
        Exception? failure = null;
        // 2026-10-30: часть мастера загрузки — сотни записей товаров подряд; подсказка соседям/телефонам/опросу ленты уходит одна на часть, а не на каждый запрос.
        using var quiet = job.Source == ReceivingJobSource.Bulk ? SyncCenter.QuietLocalChanges() : null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(guard.Token); // 2026-12-16: срок всей попытки (guard.Token уже включает остановку программы)
            cts.CancelAfter(AttemptTimeout);
            var supplier = job.Supplier?.ToSupplier();
            result = await PurchaseReceivingService.Instance
                .PostAsync(vms, supplier, job.PaidNow, job.Employee, cts.Token, job.PaymentFields, st)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return; // выход из программы: задача остаётся «отправляется», при запуске сверится с сервером
        }
        catch (Exception ex)
        {
            failure = ex;
            PosLogger.Log($"Приход в фоне: задача {job.Id} — попытка оборвалась ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
        finally
        {
            st.Changed -= OnState;
        }

        // Страховка: остановка программы могла прийти внутри PostAsync (он выпускает отмену только по токену остановки).
        if (stop.IsCancellationRequested && result is null)
            return;
        // 2026-12-16: сторож уже бросил эту попытку и задача ушла на сверку с сервером — поздний результат зависшей попытки не применяем (он мог бы затереть новое состояние).
        if (guard.Abandoned)
        {
            PosLogger.Log($"Приход в фоне: задача {job.Id} — брошенная попытка всё же дошла до конца, её результат отброшен (задача сверится с сервером).", "STOCK");
            return;
        }

        await ApplyAttemptAsync(job, map, vms, result, failure, guard).ConfigureAwait(false);
    }

    /// <summary>2026-10-26 (М1): крючок подготовки получает КОПИЮ задачи; изменённые строки (по Key) возвращаются в задачу под замком и пишутся
    /// на диск — даже если крючок упал на середине (уже подготовленные строки не готовим заново).</summary>
    private async Task PrepareJobAsync(ReceivingJob job, CancellationToken stop)
    {
        Func<ReceivingJob, CancellationToken, Task>? prepare;
        lock (_sync)
            _preparers.TryGetValue(job.Preparer ?? "", out prepare);
        if (prepare is null)
            throw new InvalidOperationException($"крючок подготовки «{job.Preparer}» не подключён");
        ReceivingJob copy;
        lock (_sync)
            copy = job.Clone();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
            cts.CancelAfter(AttemptTimeout);
            await prepare(copy, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            var byKey = copy.Lines.ToDictionary(l => l.Key);
            lock (_sync)
            {
                var changed = false;
                for (var i = 0; i < job.Lines.Count; i++)
                {
                    if (!byKey.TryGetValue(job.Lines[i].Key, out var prepared) || job.Lines[i].Outcome != prepared.Outcome)
                        continue;
                    if (job.Lines[i].ProductId == prepared.ProductId && job.Lines[i].Source == prepared.Source)
                        continue;
                    job.Lines[i] = prepared;
                    changed = true;
                }
                if (changed)
                    Save();
            }
        }
    }

    private async Task ApplyAttemptAsync(ReceivingJob job, Dictionary<ReceivingLineVm, JobLine> map, List<ReceivingLineVm> vms,
        PurchaseReceivingService.PostResult? result, Exception? failure, AttemptGuard guard)
    {
        if (guard.Abandoned)
            return; // 2026-12-16: брошенная попытка
        var st = job.State;
        lock (_sync)
        {
            foreach (var (vm, jl) in map)
            {
                if (!string.IsNullOrWhiteSpace(vm.ProductId))
                    jl.ProductId = vm.ProductId;
                jl.RefusalCode = vm.RefusalCode; // 2026-12-05: отказ, снимаемый подтверждением пользователя
            }

            if (result is not null)
                foreach (var vm in result.PostedLines)
                    if (map.TryGetValue(vm, out var jl))
                        jl.Outcome = ReceivingLineOutcome.Posted;
            foreach (var jl in map.Values.Where(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown))
            {
                string? o;
                lock (st.Gate)
                    o = st.LineOutcome.TryGetValue(jl.Key, out var v) ? v : null;
                if (o is not null && o != ReceivingLineOutcome.Posted)
                    jl.Outcome = o;
                else if (o == ReceivingLineOutcome.Posted)
                    jl.Outcome = ReceivingLineOutcome.Posted;
            }
            // С поставщиком отказ документа — отказ всем его строкам (ключ забыт, повтор — только по «Повторить»).
            if (job.Supplier is not null && st.ReceiptOutcome == ReceivingReceiptOutcome.Rejected)
                foreach (var jl in map.Values.Where(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown && !string.IsNullOrWhiteSpace(l.ProductId)))
                    jl.Outcome = ReceivingLineOutcome.Rejected;
            // 2026-12-16 (приход 821: в документ вошли 13 строк из 15): «документ проведён ⇒ строки с товаром приняты» верно только для строк, ВОШЕДШИХ в документ.
            // Строка, которой в нём нет (товар не создан, строка выпала), раньше тоже становилась «принятой» (остаток не прибавлен, долг завышен) или оставалась ждать вечно.
            if (job.Supplier is not null && st.ReceiptOutcome == ReceivingReceiptOutcome.Posted)
                foreach (var jl in map.Values.Where(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown && !string.IsNullOrWhiteSpace(l.ProductId)
                    && !st.IsLeftOut(l.Key, true)))
                    jl.Outcome = ReceivingLineOutcome.Posted;
            SettleLeftOutLines(job);

            if (st.ReceiptOutcome == ReceivingReceiptOutcome.Posted)
            {
                job.ReceiptId = st.ReceiptId;
                job.ReceiptTotal = st.ReceiptTotal;
                job.ReceiptAt = st.ReceiptAt;
            }
            // 2026-11-06: время отправки — когда сервер впервые принял приход (документ или первая строка); рядом со временем приёма показывается в списке и журнале.
            if (job.SentAt is null && (st.ReceiptOutcome == ReceivingReceiptOutcome.Posted || job.Lines.Any(l => l.Outcome == ReceivingLineOutcome.Posted)))
            {
                job.SentAt = DateTime.Now;
                PosLogger.Log($"Приход в фоне: задача {job.Id} принята сервером — принят {job.ReceivedAt:dd.MM.yyyy HH:mm}, отправлен {job.SentAt:dd.MM.yyyy HH:mm}.", "STOCK");
            }
            if (result is not null)
            {
                job.Created += result.Created;
                // Тексты отказов по строкам, которые ещё будут повторены, в итог не попадают (временные); замечания по принятым и итоговые отказы — да.
                var retryLeft = job.Lines.Any(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown) || (job.Supplier is not null && st.PostStepsPending);
                foreach (var e in result.Errors)
                    if (KeepError(job, e, retryLeft))
                        AddError(job, e);
            }
            // Причина последнего отказа — человеку («Подробнее» и статус).
            if (failure is not null)
                job.LastError = failure is OperationCanceledException ? PurchaseReceivingService.NoAnswerText : ReceivingServerMessages.Humanize(failure.Message);
            else if (result is not null && result.Errors.Count > 0)
                job.LastError = result.Errors[^1];
            Save();
        }

        await ApplyPendingStockAsync(job, guard).ConfigureAwait(false);
        if (guard.Abandoned)
            return; // 2026-12-16: пока прибавляли остатки, сторож бросил попытку — решение «что дальше» уже принято им
        // 2026-10-27 (цена склад-касса): после прихода каталог кассы читаем заново не только при новых товарах, но и когда у принятых
        // товаров менялась закупка/цена продажи (сервер мог пересчитать цену; версия каталога от этого не меняется — без этого
        // касса продавала бы по старой цене до полной загрузки раз в 15–30 мин).
        if (result is { Created: > 0 }
            || result is not null && result.PostedLines.Any(l => !l.IsNew
                && (l.Source == ReceivingSource.GlobalBase
                    || Math.Abs(l.SalePrice - l.OriginalSalePrice) > 0.004
                    || Math.Abs(l.PurchasePrice - l.OriginalPurchasePrice) > 0.004)))
            RequestCatalogRefresh();

        DecideNext(job, st, failure);
    }

    /// <summary>Что дальше после попытки: повтор / ошибка / шаги после прихода / итог.</summary>
    private void DecideNext(ReceivingJob job, ReceivingPostState st, Exception? failure)
    {
        bool retryable;
        lock (_sync)
            retryable = job.Lines.Any(l => l.Outcome is ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown) || NeedsPostSteps(job);

        if (!retryable)
        {
            Update(job, j => j.Status = ReceivingJobStatus.Finishing);
            return;
        }

        // Повтор. 429 («слишком часто»), авария сервера и нет входа попыток не тратят: ждём, сколько просит сервер / пока вернётся связь.
        var code = st.LastStatusCode;
        if (code is null && failure is not null and not ApiException && ServerOutageMonitor.IsServerFailure(failure))
            code = 0; // 2026-11-06: исключение без ответа сервера (таймаут попытки, обрыв) — «нет ответа»
        if (code == 429)
        {
            var wait = ApiThrottleWait();
            Update(job, j =>
            {
                j.Status = ReceivingJobStatus.RetryWait;
                j.WaitingForServer = false;
                j.NextAttemptAt = DateTime.UtcNow + wait;
            });
            return;
        }
        if (ServerOutageMonitor.IsOutage || code == 401)
        {
            Update(job, j =>
            {
                j.Status = ReceivingJobStatus.RetryWait;
                j.WaitingForServer = true;
                // Авария: вернётся связь — воркер проснётся сам (StateChanged). Нет входа (401): проверим через ServerPoll.
                j.NextAttemptAt = ServerOutageMonitor.IsOutage ? null : DateTime.UtcNow + ServerPoll;
            });
            return;
        }

        bool exhausted;
        var noAnswer = IsNoAnswerStatus(code);
        lock (_sync)
        {
            job.Attempts++;
            // 2026-11-06: офлайн-приход — «сервер не отвечает» (обрыв, таймаут, 502–504) приход не убивает: попыток не жалеем, пауза растёт до 5 мин, пока не появится связь.
            exhausted = job.Attempts > MaxRetries && !noAnswer;
            if (noAnswer && job.Attempts > MaxRetries)
                job.Attempts = MaxRetries;
        }
        if (exhausted)
        {
            Update(job, j =>
            {
                j.LastError ??= PurchaseReceivingService.NoAnswerText;
                AddError(j, j.LastError);
                SetFinalStatus(j);
            });
            RaiseFinished(job);
            return;
        }
        var delay = RetryDelays[Math.Min(job.Attempts - 1, RetryDelays.Length - 1)];
        var block = ApiThrottle.RemainingBlock;
        if (block > delay)
            delay = block;
        Update(job, j =>
        {
            j.Status = ReceivingJobStatus.RetryWait;
            j.WaitingForServer = noAnswer; // 2026-11-06: «ждёт связь с сервером» — вернётся связь, ExpediteWaiting снимет паузу
            j.NextAttemptAt = DateTime.UtcNow + delay;
        });
        if (noAnswer)
            PosLogger.Log($"Приход в фоне: задача {job.Id} — сервер не ответил, приход сохранён; следующая попытка через {delay.TotalSeconds:0} с или сразу при возвращении связи.", "STOCK");
    }

    /// <summary>2026-11-06: 0 — сбой без ответа (обрыв, таймаут), 408, 502–504 и 520–524 (Cloudflare): сервер недоступен, а не отказал по существу.</summary>
    internal static bool IsNoAnswerStatus(int? code) => code is 0 or 408 or 502 or 503 or 504 or (>= 520 and <= 524);

    private static bool IsNoAnswerException(Exception ex) =>
        ex is ApiException api ? IsNoAnswerStatus(api.StatusCode) : ServerOutageMonitor.IsServerFailure(ex);

    private static TimeSpan ApiThrottleWait()
    {
        var block = ApiThrottle.RemainingBlock + TimeSpan.FromSeconds(1);
        return block > ThrottleMinWait ? block : ThrottleMinWait;
    }

    // ------------------------------------------------------------------ шаги после прихода

    /// <summary>Остатки плиток принятых строк — только после ответа сервера, от ТЕКУЩЕГО остатка плитки (продажи за это время не откатываются).
    /// Отметка StockApplied пишется сразу: второй раз не прибавляем.</summary>
    /// <summary>2026-12-16 (случай клиента из России: «Отправляется…» 3,5 часа): этот шаг идёт уже ПОСЛЕ ответа сервера, но пока задача в «Отправляется», и раньше он не имел ни токена, ни срока
    /// (запрос остатка на каждую строку, ожидание UI-потока). Теперь: общий срок <see cref="StockApplyBudget"/>, срок ожидания UI <see cref="StockUiWait"/>, строка не прибавляется
    /// дважды (занята другой — пропускаем). Не успели — плитка перечитается с сервера (ScheduleStockReread), остаток не двоится.</summary>
    private async Task ApplyPendingStockAsync(ReceivingJob job, AttemptGuard guard)
    {
        List<(JobLine Line, bool Restored)> todo;
        lock (_sync)
            todo = job.Lines.Where(l => l.Outcome == ReceivingLineOutcome.Posted && !l.IsNew && !l.StockApplied && !string.IsNullOrWhiteSpace(l.ProductId))
                .Select(l => (l, _restoredKeys.Contains(l.Key))).ToList(); // 2026-11-12 (Л-1): строка поднята с диска — остаток с сервера
        if (todo.Count == 0)
            return;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(guard.Token);
        budget.CancelAfter(StockApplyBudget);
        foreach (var (jl, restored) in todo)
        {
            if (guard.Abandoned)
                return;
            var claim = job.Id + "|" + jl.Key;
            lock (_sync)
                if (!_stockClaims.Add(claim))
                    continue; // эту строку прямо сейчас прибавляет другая (брошенная) попытка — второй раз не прибавляем
            try
            {
                await ApplyStockToTileAsync(jl, restored, budget.Token).ConfigureAwait(false);
                if (guard.Abandoned)
                    return;
                lock (_sync)
                {
                    jl.StockApplied = true;
                    _restoredKeys.Remove(jl.Key);
                    Save();
                }
            }
            finally
            {
                lock (_sync)
                    _stockClaims.Remove(claim);
            }
        }
    }

    private async Task FinishAsync(ReceivingJob job, CancellationToken stop, AttemptGuard guard)
    {
        Update(job, j => { j.Status = ReceivingJobStatus.Finishing; j.WaitingForServer = false; j.NextAttemptAt = null; j.AttemptStartedAt = guard.StartedUtc; });
        await ApplyPendingStockAsync(job, guard).ConfigureAwait(false);
        if (guard.Abandoned)
            return;

        PurchaseReceivingService.PostResult built;
        PurchaseReceivingService.Supplier? supplier;
        lock (_sync)
        {
            var posted = job.Lines.Where(l => l.Outcome == ReceivingLineOutcome.Posted).ToList();
            built = new PurchaseReceivingService.PostResult(posted.Select(l => l.ToVm()).ToList(), posted.Sum(l => l.LineTotal), job.Created,
                job.Errors.ToList(), job.ReceiptId, job.ReceiptTotal, job.ReceiptAt, job.State.ReceiptKey, job.State.ServerNumber);
            supplier = job.Supplier?.ToSupplier();
        }

        var texts = new List<string>();
        Exception? failure = null;
        if (built.PostedLines.Count > 0)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(guard.Token); // 2026-12-16: срок всей попытки
                cts.CancelAfter(TimeSpan.FromSeconds(120));

                // Долг поставщику — для склада и накладной (Source закупок — у финишера окна).
                if (supplier is not null && !job.PaidNow && !job.DebtDone && job.Source is ReceivingJobSource.Warehouse or ReceivingJobSource.Invoice)
                {
                    var api = Api;
                    if (api is null)
                        throw new InvalidOperationException("нет клиента API");
                    var debt = await SupplierDebtRecorder.RecordAfterReceiptAsync(api, supplier, built, job.DebtDays,
                        job.Source == ReceivingJobSource.Invoice ? "invoice" : "receipt", cts.Token).ConfigureAwait(false);
                    lock (_sync)
                    {
                        job.DebtDone = true;
                        if (debt is not null)
                            job.Summary = (job.Summary is { Length: > 0 } s ? s + "\n" : "") + SupplierDebtRecorder.ResultText(debt);
                        Save();
                    }
                }

                if (job.Source == ReceivingJobSource.Purchases && !job.FinisherDone)
                {
                    PurchaseFinisher? fin;
                    lock (_sync)
                        _finishers.TryGetValue(job.Finisher ?? "purchases", out fin);
                    if (fin is null)
                    {
                        lock (_sync)
                        {
                            AddError(job, Tr.T("Приход проведён, но обработчик оплаты закупки не подключён — оформите оплату вручную.",
                                "Кирүү өткөрүлдү, бирок сатып алуунун төлөм иштеткичи туташкан эмес — төлөмдү кол менен жасаңыз.",
                                "The delivery is posted, but the purchase payment handler is not connected — record the payment manually.",
                                "Mal kabulü işlendi ancak alım ödeme işleyicisi bağlı değil — ödemeyi elle yapın.",
                                "Kirim o'tkazildi, lekin xarid to'lovi ishlovchisi ulanmagan — to'lovni qo'lda rasmiylashtiring."));
                            job.FinisherDone = true;
                            Save();
                        }
                    }
                    else
                    {
                        var fr = await fin.Run(job.Clone(), built, cts.Token).ConfigureAwait(false);
                        lock (_sync)
                        {
                            if (fr.Errors is { Count: > 0 })
                                foreach (var e in fr.Errors)
                                    AddError(job, e);
                            if (!string.IsNullOrWhiteSpace(fr.Text))
                                job.Summary = (job.Summary is { Length: > 0 } s ? s + "\n" : "") + fr.Text;
                            job.FinisherDone = fr.Done;
                            Save();
                        }
                        if (!fr.Done)
                            failure = new InvalidOperationException(fr.Text ?? "шаг после прихода не выполнен");
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failure = ex;
                PosLogger.Log($"Приход в фоне: задача {job.Id} — шаг после прихода не выполнен ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }
        }

        if (guard.Abandoned)
            return; // 2026-12-16: сторож уже бросил эту попытку — итог за него решит следующий проход

        if (failure is not null)
        {
            // Приход проведён, не прошёл долг/оплата: повторяем только эти шаги (отметки DebtDone/FinisherDone), потом — внимание кассира.
            bool exhausted;
            lock (_sync)
            {
                job.LastError = failure is OperationCanceledException ? PurchaseReceivingService.NoAnswerText : ReceivingServerMessages.Humanize(failure.Message);
                job.Attempts++;
                // 2026-11-06: офлайн-приход — шаги после прихода (долг, оплата) при пропавшей связи не сдаются: ждём связь, пауза до 5 мин.
                var noAnswer = IsNoAnswerException(failure);
                if (noAnswer && job.Attempts > MaxRetries)
                    job.Attempts = MaxRetries;
                exhausted = job.Attempts > MaxRetries;
            }
            if (!exhausted)
            {
                var delay = RetryDelays[Math.Min(job.Attempts - 1, RetryDelays.Length - 1)];
                var waitLink = IsNoAnswerException(failure);
                Update(job, j => { j.Status = ReceivingJobStatus.RetryWait; j.WaitingForServer = waitLink; j.NextAttemptAt = DateTime.UtcNow + delay; });
                return;
            }
            lock (_sync)
                AddError(job, Tr.T("Приход проведён, но долг или оплата не записаны: ", "Кирүү өткөрүлдү, бирок карыз же төлөм жазылган жок: ",
                    "The delivery is posted, but the debt or payment was not recorded: ", "Mal kabulü işlendi ancak borç veya ödeme kaydedilmedi: ",
                    "Kirim o'tkazildi, lekin qarz yoki to'lov yozilmadi: ") + job.LastError);
            Update(job, j => { SetFinalStatus(j, forcePartial: true); });
            RaiseFinished(job);
            return;
        }

        Update(job, j =>
        {
            if (built.PostedLines.Count > 0)
                j.Summary = PurchaseReceivingService.SummaryText(built) + (j.Summary is { Length: > 0 } s ? "\n" + s : "");
            SetFinalStatus(j);
        });
        RaiseFinished(job);
    }

    /// <summary>Итоговый статус по строкам. Под lock (_sync) вызывает Update.</summary>
    private static void SetFinalStatus(ReceivingJob j, bool forcePartial = false)
    {
        var posted = j.Lines.Count(l => l.Outcome == ReceivingLineOutcome.Posted);
        var anyCheck = j.Lines.Any(l => l.Outcome == ReceivingLineOutcome.Check);
        j.WaitingForServer = false;
        j.NextAttemptAt = null;
        j.FinishedAt = DateTime.Now;
        if (posted == j.Lines.Count && !forcePartial)
            j.Status = ReceivingJobStatus.Done;
        else if (posted > 0)
            j.Status = ReceivingJobStatus.Partial;
        else if (anyCheck)
            j.Status = ReceivingJobStatus.NeedsCheck;
        else
            j.Status = ReceivingJobStatus.Failed;
        if (j.Status != ReceivingJobStatus.Done)
            j.LastError ??= j.Errors.LastOrDefault();
        // Готовая задача не держит тяжёлое: размеры строк и состояние повторов нужны только пока приход не завершён.
        if (j.Status == ReceivingJobStatus.Done)
        {
            foreach (var l in j.Lines)
            {
                l.VariantQuantities = null;
                l.VariantLabels = null;
            }
            // 2026-10-26 (М1): готовая часть массовой пачки — совсем без строк и состояния повторов, остаются счётчики
            // (15 000 строк = 150 частей; иначе queue.json раздувается и переписывается целиком после каждого шага).
            if (j.Source == ReceivingJobSource.Bulk)
            {
                j.CompactedLineCount = j.Lines.Count;
                j.CompactedPostedCount = posted;
                j.CompactedTotal = j.Lines.Sum(l => l.LineTotal);
                j.Lines.Clear();
                j.Signature = ""; // подпись строк ~2 КБ на часть; защита от двойного нажатия нужна только первые 3 с
                j.State = new ReceivingPostState();
            }
        }
    }

    private static bool KeepError(ReceivingJob job, string error, bool retryLeft)
    {
        var line = job.Lines.FirstOrDefault(l => l.ProductName.Length > 0 && error.StartsWith(l.ProductName + ":", StringComparison.Ordinal));
        if (line is null)
            return !retryLeft;
        return line.Outcome is not (ReceivingLineOutcome.Pending or ReceivingLineOutcome.Unknown);
    }

    private static void AddError(ReceivingJob job, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || job.Errors.Contains(text) || job.Errors.Count >= 50)
            return;
        job.Errors.Add(text);
    }

    // ------------------------------------------------------------------ каталог кассы

    /// <summary>Остаток плитки = ТЕКУЩИЙ остаток + принятое (чтение и запись — в одном заходе UI-потока, чтобы подряд идущие
    /// приходы одного товара не потеряли друг друга).</summary>
    private static async Task ApplyStockToTileAsync(JobLine line, bool restoredFromFile, CancellationToken ct)
    {
        // 2026-11-11 (Д-4): «упаковка с поштучной продажей» у товара склада — приход в упаковках, а плитка до перевода в упаковки (convert-to-packages) в штуках:
        // «остаток плитки + принятое» смешало бы единицы (100 шт + 1 упак. = 101). Остаток после прихода — с сервера: он уже учёл и перевод, и приход.
        // 2026-11-12 (Л-1, аудит Fable): то же для строки, поднятой из queue.json после перезапуска: каталог уже загружен с сервера и мог включить её приход (ответ принят до выключения,
        // отметка StockApplied не записана) — «плитка + принятое» задвоило бы его.
        if (line.PackSaleSize >= 2 || restoredFromFile)
        {
            if (!await StockSyncService.ApplyServerStockAfterReceiptAsync(line.ProductId!, ct).ConfigureAwait(false)) // 2026-12-16: со сроком (раньше запрос без токена)
                StockSyncService.ScheduleStockReread(line.ProductId!, TimeSpan.FromSeconds(5));
            return;
        }

        double? next = null;
        var mustWeigh = false;
        try
        {
            // 2026-12-16: ожидание UI-потока — со сроком (StockUiWait). Состояние действия: 0 — ждёт UI, 1 — выполняется, 2 — отменено по сроку (на UI оно тогда ничего не сделает:
            // иначе позднее выполнение прибавило бы остаток второй раз после перечитывания с сервера).
            var uiState = 0;
            var uiTask = UiDispatcherHolder.InvokeAsync(() =>
            {
                if (Interlocked.CompareExchange(ref uiState, 1, 0) != 0)
                    return;
                var tile = CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, line.ProductId, StringComparison.OrdinalIgnoreCase));
                if (tile is null)
                    return;
                mustWeigh = tile.MustWeigh;
                next = Math.Round(tile.Quantity + line.Quantity, 6); // 2026-10-31: только шум double, показ не округляется
                StockSyncService.ApplyQuantityToTile(tile, next.Value, mustWeigh);
            });
            try
            {
                await uiTask.WaitAsync(StockUiWait, ct).ConfigureAwait(false);
            }
            catch (Exception waitEx) when (waitEx is TimeoutException or OperationCanceledException)
            {
                if (Interlocked.CompareExchange(ref uiState, 2, 0) == 0)
                {
                    PosLogger.Log($"Приход в фоне: интерфейс не ответил за {StockUiWait.TotalSeconds:0} с — остаток товара {line.ProductId} на плитку не прибавлен, перечитаем с сервера.", "WARNING");
                    StockSyncService.ScheduleStockReread(line.ProductId!, FeedStockGuard.LocalTouchWindow + TimeSpan.FromSeconds(5));
                    return;
                }
                await uiTask.ConfigureAwait(false); // действие уже идёт на UI-потоке и короткое — дожидаемся
            }
            if (next is { } value)
                CatalogCacheService.PersistProductStock(line.ProductId!, value, mustWeigh);
            // 2026-11-12 (Л-6, аудит Fable): пока приход ждал, лента по товару отбрасывалась, а чужие продажи/приходы за это время (иногда часы) на плитку не попали.
            // После прибавки товар всегда перечитывается с сервера, когда окно защиты «трогали недавно» пройдёт.
            StockSyncService.ScheduleStockReread(line.ProductId!, FeedStockGuard.LocalTouchWindow + TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            // 2026-11-06 (Б-13): одна запись в 10 минут на причину (текст ошибки), а не по строке на каждый товар прихода.
            PosLogger.LogThrottled("receiving-stock-" + ex.Message, $"Приход в фоне: остаток товара {line.ProductId} в каталоге не обновлён ({ex.Message}).", "WARNING");
        }
    }

    private int _refreshRunning;
    private bool _refreshPending;
    private DateTime _lastRefreshUtc = DateTime.MinValue;

    /// <summary>Новые товары созданы — каталог кассы обновляется в фоне (не ждём; пачка задач — не чаще раза в минуту).</summary>
    private void RequestCatalogRefresh()
    {
        lock (_sync)
            _refreshPending = true;
        if (Interlocked.CompareExchange(ref _refreshRunning, 1, 0) != 0)
            return;
        Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var wait = _lastRefreshUtc + CatalogRefreshMinInterval - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero)
                        await Task.Delay(wait).ConfigureAwait(false);
                    while (ServerOutageMonitor.IsOutage)
                        await Task.Delay(ServerPoll).ConfigureAwait(false);
                    lock (_sync)
                    {
                        if (!_refreshPending)
                            break;
                        _refreshPending = false;
                    }
                    try
                    {
                        await (CatalogRefresher?.Invoke() ?? CatalogCacheService.RefreshFromApiAsync()).ConfigureAwait(false);
                        _lastRefreshUtc = DateTime.UtcNow;
                        CatalogRefreshed?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        _lastRefreshUtc = DateTime.UtcNow;
                        PosLogger.Log($"Приход в фоне: каталог после создания товаров не обновлён: {ex.Message}", "WARNING");
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _refreshRunning, 0);
                bool again;
                lock (_sync)
                    again = _refreshPending;
                if (again)
                    RequestCatalogRefresh();
            }
        }).FireAndForget("приход в фоне: служебная задача"); // 2026-12-17: ошибка фона — в журнал
    }
}
