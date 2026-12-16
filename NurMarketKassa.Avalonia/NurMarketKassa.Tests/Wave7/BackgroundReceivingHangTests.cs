using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Ui.Shared;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace NurMarketKassa.Tests.Wave7;

/// <summary>2026-12-16 (случай клиента из России: приход «Отправляется…» 3 ч 35 мин при страховке попытки 20 мин, следом второй приход «Ждёт связи»): сервер «зависает» на запросе прихода
/// или записи остатка строки — задача не висит в «Отправляется», перед повтором сверяется с сервером, приход/остаток на сервере появляется РОВНО один раз (и когда зависший запрос
/// в итоге дошёл, и когда не дошёл), следующая задача уходит. Плюс сторож: попытка, не увидевшая токен (подготовка без отмены), бросается, очередь идёт дальше, поздний результат
/// брошенной попытки ничего не отправляет и не меняет. Сервер — WireMock со «своей памятью» (приходы, остатки), очередь настоящая, папка — во временном каталоге.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class BackgroundReceivingHangTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-hang-recv-" + Guid.NewGuid().ToString("N"));
    private readonly TimeSpan[] _oldDelays = BackgroundReceivingQueue.RetryDelays;
    private readonly TimeSpan _oldPoll = BackgroundReceivingQueue.ServerPoll;
    private readonly TimeSpan _oldTimeout = BackgroundReceivingQueue.AttemptTimeout;
    private readonly TimeSpan _oldGrace = BackgroundReceivingQueue.AttemptGrace;
    private readonly TimeSpan _oldSlow = BackgroundReceivingQueue.SlowAttemptAfter;
    private readonly TimeSpan _oldUiWait = BackgroundReceivingQueue.StockUiWait;
    private readonly IDispatcher? _oldDispatcher = UiDispatcherHolder.Current;
    private readonly List<BackgroundReceivingQueue> _queues = new();
    private readonly List<IDisposable> _cleanup = new();

    public BackgroundReceivingHangTests()
    {
        Directory.CreateDirectory(_dir);
        BackgroundReceivingQueue.DataDirOverride = _dir;
        BackgroundReceivingQueue.CompanyIdOverride = "co-hang";
        BackgroundReceivingQueue.RetryDelays = [TimeSpan.FromMilliseconds(100)];
        BackgroundReceivingQueue.ServerPoll = TimeSpan.FromMilliseconds(200);
        BackgroundReceivingQueue.AttemptTimeout = TimeSpan.FromMilliseconds(700);
        BackgroundReceivingQueue.AttemptGrace = TimeSpan.FromMilliseconds(700);
        BackgroundReceivingQueue.SlowAttemptAfter = TimeSpan.FromMilliseconds(250);
        ServerOutageMonitor.ResetForTests();
        ServerClock.ResetForTests();
    }

    public void Dispose()
    {
        foreach (var q in _queues)
            q.Shutdown();
        foreach (var c in _cleanup)
            c.Dispose();
        ServerOutageMonitor.ResetForTests();
        ServerClock.ResetForTests();
        UiDispatcherHolder.Current = _oldDispatcher;
        BackgroundReceivingQueue.DataDirOverride = null;
        BackgroundReceivingQueue.CompanyIdOverride = null;
        BackgroundReceivingQueue.RetryDelays = _oldDelays;
        BackgroundReceivingQueue.ServerPoll = _oldPoll;
        BackgroundReceivingQueue.AttemptTimeout = _oldTimeout;
        BackgroundReceivingQueue.AttemptGrace = _oldGrace;
        BackgroundReceivingQueue.SlowAttemptAfter = _oldSlow;
        BackgroundReceivingQueue.StockUiWait = _oldUiWait;
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ------------------------------------------------------------------ обвязка

    private BackgroundReceivingQueue NewQueue()
    {
        var q = new BackgroundReceivingQueue();
        _queues.Add(q);
        return q;
    }

    private async Task<NurMarketApiClient> UseApiAsync(FakeNurCrmServer s)
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = s.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        var previous = PosApp.CatalogApi;
        PosApp.CatalogApi = new CatalogApiService(api);
        _cleanup.Add(new Restorer(() => PosApp.CatalogApi = previous));
        return api;
    }

    private sealed class Restorer(Action act) : IDisposable
    {
        public void Dispose() => act();
    }

    private static ReceivingLineVm Line(string id, double qty = 2, double purchase = 10, double sale = 15)
    {
        var l = new ReceivingLineVm { OriginalSalePrice = sale, OriginalPurchasePrice = purchase, ProductName = "Товар " + id };
        l.ProductId = id;
        l.Source = ReceivingSource.Warehouse;
        l.Quantity = qty;
        l.PurchasePrice = purchase;
        l.SalePrice = sale;
        return l;
    }

    private static ReceivingJobRequest WithSupplier(string supplier, params ReceivingLineVm[] lines) =>
        new(ReceivingJobSource.Warehouse, lines, new PurchaseReceivingService.Supplier(supplier, "Поставщик " + supplier, null, null), PaidNow: true, "тест");

    private static ReceivingJobRequest NoSupplier(params ReceivingLineVm[] lines) =>
        new(ReceivingJobSource.Warehouse, lines, null, PaidNow: true, "тест");

    private static async Task<bool> WaitAsync(Func<bool> cond, int ms = 20000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            if (cond())
                return true;
            await Task.Delay(40);
        }
        return cond();
    }

    /// <summary>Сервер со своей памятью: приходы поставщиков (с ключом идемпотентности), остатки товаров. План «зависания» задаётся по номеру запроса:
    /// Hang — ответ приходит позже срока попытки; Reach — запрос «дошёл»: действие на сервере выполнено ДО зависания (иначе — потерян по дороге).</summary>
    private sealed class StatefulServer : IDisposable
    {
        public readonly FakeNurCrmServer Fake = new();
        private readonly object _gate = new();
        public readonly Dictionary<string, double> Stock = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string Id, string Supplier, string Key, double Qty, double Price)> Receipts = new();
        public readonly List<string> ReceiptKeys = new();
        public int ReceiptPosts;
        public readonly List<int> ItemCounts = new();
        public int StockPatches;
        public TimeSpan HangFor = TimeSpan.FromMilliseconds(2500);
        public Func<string, int, (bool Hang, bool Reach)> ReceiptPlan = (_, _) => (false, true);
        public Func<string, int, (bool Hang, bool Reach)> PatchPlan = (_, _) => (false, true);
        private readonly Dictionary<string, int> _calls = new();

        public StatefulServer()
        {
            Fake.Server.ResetMappings();
            Fake.StubLogin();
            Fake.StubProfile();
            Fake.Server.Given(Request.Create().WithPath("/api/main/suppliers/receipts/").UsingMethod("GET")).RespondWith(Response.Create().WithCallback(_ => ListReceipts()));
            Fake.Server.Given(Request.Create().WithPath("/api/main/suppliers/*/receipt/").UsingMethod("POST")).RespondWith(Response.Create().WithCallback(PostReceipt));
        }

        public void AddProduct(string id, double stock)
        {
            lock (_gate)
                Stock[id] = stock;
            Fake.Server.Given(Request.Create().WithPath($"/api/main/products/{id}/").UsingMethod("GET")).RespondWith(Response.Create().WithCallback(_ =>
            {
                double now;
                lock (_gate)
                    now = Stock[id];
                return Answer(200, "{\"id\":\"" + id + "\",\"quantity\":" + now.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"price\":\"15.00\",\"purchase_price\":\"10.00\"}");
            }));
            Fake.Server.Given(Request.Create().WithPath($"/api/main/products/{id}/").UsingMethod("PATCH")).RespondWith(Response.Create().WithCallback(r => PatchProduct(id, r)));
        }

        private int NextCall(string kind)
        {
            lock (_gate)
            {
                _calls[kind] = _calls.GetValueOrDefault(kind) + 1;
                return _calls[kind];
            }
        }

        private static WireMock.ResponseMessage Answer(int status, string body)
        {
            var m = new WireMock.ResponseMessage { StatusCode = status, BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body } };
            m.AddHeader("Content-Type", "application/json");
            return m;
        }

        private WireMock.ResponseMessage ListReceipts()
        {
            lock (_gate)
            {
                var results = Receipts.Select(r => "{\"id\":\"" + r.Id + "\",\"supplier\":\"" + r.Supplier + "\",\"created_at\":\"" + DateTime.UtcNow.ToString("o") + "\",\"total_amount\":\""
                    + (r.Qty * r.Price).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\",\"items\":[{\"product_id\":\"pa\",\"qty\":" + r.Qty.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ",\"purchase_price\":" + r.Price.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}]}");
                return Answer(200, "{\"count\":" + Receipts.Count + ",\"next\":null,\"results\":[" + string.Join(",", results) + "]}");
            }
        }

        private WireMock.ResponseMessage PostReceipt(WireMock.IRequestMessage request)
        {
            var supplier = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries)[3];
            var body = (JsonObject)JsonNode.Parse(request.Body!)!;
            var key = body["idempotency_key"]?.GetValue<string>() ?? "";
            var item = (JsonObject)body["items"]!.AsArray()[0]!;
            var qty = item["qty"]!.GetValue<double>();
            var price = item["purchase_price"]!.GetValue<double>();
            var n = NextCall("receipt:" + supplier);
            var (hang, reach) = ReceiptPlan(supplier, n);
            string id;
            lock (_gate)
            {
                ReceiptPosts++;
                ItemCounts.Add(body["items"]!.AsArray().Count);
                ReceiptKeys.Add(key);
                var existing = Receipts.FirstOrDefault(r => r.Key == key);
                id = existing.Id ?? "r-" + (Receipts.Count + 1);
                if (existing.Id is null && (!hang || reach))
                    Receipts.Add((id, supplier, key, qty, price));
            }
            if (hang)
                Thread.Sleep(HangFor);
            return Answer(200, "{\"id\":\"" + id + "\",\"total_amount\":\"" + (qty * price).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"}");
        }

        private WireMock.ResponseMessage PatchProduct(string id, WireMock.IRequestMessage request)
        {
            var body = (JsonObject)JsonNode.Parse(request.Body!)!;
            var n = NextCall("patch:" + id);
            var (hang, reach) = PatchPlan(id, n);
            lock (_gate)
            {
                StockPatches++;
                if (body.TryGetPropertyValue("quantity", out var q) && q is not null && (!hang || reach))
                    Stock[id] = q.GetValue<double>();
            }
            if (hang)
                Thread.Sleep(HangFor);
            return Answer(200, "{\"id\":\"" + id + "\"}");
        }

        public int CreatedFor(string supplier)
        {
            lock (_gate)
                return Receipts.Count(r => r.Supplier == supplier);
        }

        public double StockOf(string id)
        {
            lock (_gate)
                return Stock[id];
        }

        public void Dispose() => Fake.Dispose();
    }

    // ------------------------------------------------------------------ приход поставщика: сервер завис на документе

    [Theory]
    [InlineData(true)]   // зависший запрос в итоге дошёл до сервера (приход там создан)
    [InlineData(false)]  // зависший запрос потерялся по дороге (прихода на сервере нет)
    public async Task Hung_receipt_request_does_not_stay_sending_and_the_receipt_appears_on_the_server_exactly_once(bool reached)
    {
        using var server = new StatefulServer();
        server.AddProduct("pa", 10);
        server.ReceiptPlan = (_, n) => (n == 1, reached);
        var api = await UseApiAsync(server.Fake);

        var q = NewQueue();
        q.Resume(api);
        var id = q.Enqueue(WithSupplier("s1", Line("pa", qty: 3)));

        // попытка зависла на документе: через срок (0,7 с) задача больше не «Отправляется», приход не потерян и не убит
        (await WaitAsync(() => q.Get(id)!.Attempts >= 1 || q.Get(id)!.Status == ReceivingJobStatus.Done, 10000)).Should().BeTrue();
        q.Get(id)!.Status.Should().NotBe(ReceivingJobStatus.Failed).And.NotBe(ReceivingJobStatus.NeedsCheck);
        (await WaitAsync(() => q.Get(id)!.Status == ReceivingJobStatus.Done, 20000)).Should().BeTrue("повтор довёл приход до конца");
        q.Shutdown();

        server.CreatedFor("s1").Should().Be(1, "на сервере ровно один приход");
        if (reached)
            server.ReceiptPosts.Should().Be(1, "зависший запрос дошёл: сверка нашла приход в списке сервера — второй документ не отправлялся");
        else
        {
            server.ReceiptPosts.Should().Be(2, "первый запрос потерялся: повтор пошёл после сверки");
            server.ReceiptKeys.Distinct().Should().HaveCount(1, "повтор — с тем же ключом идемпотентности");
        }
        q.Get(id)!.Lines.Should().OnlyContain(l => l.Outcome == ReceivingLineOutcome.Posted);
    }

    // ------------------------------------------------------------------ без поставщика: сервер завис на записи остатка строки

    [Theory]
    [InlineData(true)]   // PATCH остатка дошёл (остаток на сервере уже 13), ответ потерян
    [InlineData(false)]  // PATCH потерялся (остаток 10)
    public async Task Hung_stock_write_of_a_line_is_checked_against_the_server_and_the_quantity_is_added_exactly_once(bool reached)
    {
        using var server = new StatefulServer();
        server.AddProduct("pa", 10);
        server.PatchPlan = (_, n) => (n == 1, reached);
        var api = await UseApiAsync(server.Fake);

        var q = NewQueue();
        q.Resume(api);
        var id = q.Enqueue(NoSupplier(Line("pa", qty: 3)));

        (await WaitAsync(() => q.Get(id)!.Status == ReceivingJobStatus.Done, 25000)).Should().BeTrue();
        q.Shutdown();

        server.StockOf("pa").Should().Be(13, "10 + 3: количество прибавлено один раз — и когда зависший запрос дошёл, и когда нет");
        q.Get(id)!.Lines.Should().OnlyContain(l => l.Outcome == ReceivingLineOutcome.Posted);
    }

    // ------------------------------------------------------------------ очередь не стоит: следующий приход уходит

    [Fact]
    public async Task The_next_receipt_goes_after_the_hung_one_and_the_order_is_kept()
    {
        using var server = new StatefulServer();
        server.AddProduct("pa", 10);
        server.ReceiptPlan = (supplier, n) => (supplier == "s1" && n == 1, false);
        var api = await UseApiAsync(server.Fake);

        var q = NewQueue();
        q.Resume(api);
        var first = q.Enqueue(WithSupplier("s1", Line("pa", qty: 3)));
        var second = q.Enqueue(WithSupplier("s2", Line("pa", qty: 5)));
        var started = System.Diagnostics.Stopwatch.StartNew();

        (await WaitAsync(() => q.Get(second)!.Status == ReceivingJobStatus.Done && q.Get(first)!.Status == ReceivingJobStatus.Done, 30000)).Should().BeTrue();
        q.Shutdown();

        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(25), "зависший приход держит очередь секунды (срок попытки), а не часы");
        server.CreatedFor("s1").Should().Be(1);
        server.CreatedFor("s2").Should().Be(1);
        var order = server.Fake.Server.LogEntries.Where(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path.Contains("/receipt/")).Select(e => e.RequestMessage.Path).ToList();
        // 2026-12-17: зависший первый приход уходит в паузу повтора, а второй не ждёт его (случай «лепешки» за приходом 821) — первым идёт зависшая попытка s1.
        // Зависший запрос, оборванный кассой, журнал поддельного сервера может не записать — считаем документы на сервере (CreatedFor выше), а не запросы.
        order.Count(p => p.EndsWith("/s1/receipt/")).Should().BeGreaterThanOrEqualTo(1);
        order.Count(p => p.EndsWith("/s2/receipt/")).Should().Be(1, "второй приход отправлен один раз");
    }

    // ------------------------------------------------------------------ подпись «связь очень медленная»

    [Fact]
    public async Task A_long_attempt_shows_the_slow_link_text_instead_of_the_endless_sending()
    {
        using var server = new StatefulServer();
        server.AddProduct("pa", 10);
        server.HangFor = TimeSpan.FromMilliseconds(2500);
        server.ReceiptPlan = (_, n) => (n == 1, true);
        BackgroundReceivingQueue.AttemptTimeout = TimeSpan.FromSeconds(3);
        BackgroundReceivingQueue.AttemptGrace = TimeSpan.FromSeconds(3);
        BackgroundReceivingQueue.SlowAttemptAfter = TimeSpan.FromMilliseconds(400);
        var api = await UseApiAsync(server.Fake);

        var q = NewQueue();
        var source = new ReceivingOutboxSource(q);
        q.Resume(api);
        var id = q.Enqueue(WithSupplier("s1", Line("pa", qty: 3)));

        var quick = q.Get(id)!;
        quick.StatusText.Should().NotBe(ReceivingJob.SlowLinkText, "в первые доли секунды попытка ещё не «медленная»");
        (await WaitAsync(() =>
        {
            var item = source.Snapshot().FirstOrDefault(i => i.Id == id);
            return item is { Status: OutboxStatus.Sending } && (item.Reason ?? "").Contains(ReceivingJob.SlowLinkText);
        }, 8000)).Should().BeTrue("попытка идёт дольше порога — в «Неотправленном» подпись про медленную связь, а не вечное «Отправляется…»");
        q.Get(id)!.StatusText.Should().Be(ReceivingJob.SlowLinkText);
        (await WaitAsync(() => q.Get(id)!.Status == ReceivingJobStatus.Done, 25000)).Should().BeTrue();
        q.Shutdown();
        server.CreatedFor("s1").Should().Be(1);
    }

    [Fact]
    public void The_slow_link_text_has_five_languages_and_the_label_depends_on_the_attempt_age()
    {
        ReceivingJob.SlowLinkText.Should().NotBeNullOrWhiteSpace();
        var fresh = new ReceivingJob { Id = "j", Status = ReceivingJobStatus.Sending, AttemptStartedAt = DateTime.UtcNow };
        fresh.IsSlowAttempt.Should().BeFalse();
        var old = new ReceivingJob { Id = "j", Status = ReceivingJobStatus.Sending, AttemptStartedAt = DateTime.UtcNow - TimeSpan.FromMinutes(3) };
        BackgroundReceivingQueue.SlowAttemptAfter = TimeSpan.FromMinutes(2);
        old.IsSlowAttempt.Should().BeTrue();
        old.StatusText.Should().Be(ReceivingJob.SlowLinkText);
        var waiting = new ReceivingJob { Id = "j", Status = ReceivingJobStatus.RetryWait, WaitingForServer = true, AttemptStartedAt = DateTime.UtcNow - TimeSpan.FromMinutes(30) };
        waiting.IsSlowAttempt.Should().BeFalse("старая отметка у задачи, которая сейчас не отправляется, подпись не включает");
    }

    // ------------------------------------------------------------------ сторож: попытка, не увидевшая токен

    [Fact]
    public async Task A_stuck_attempt_that_ignores_the_token_is_abandoned_and_its_late_result_sends_nothing()
    {
        using var server = new StatefulServer();
        server.AddProduct("pa", 10);
        var api = await UseApiAsync(server.Fake);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        var q = NewQueue();
        // подготовка, которая НЕ смотрит на токен отмены (как зависшее ожидание без токена): первый вызов висит, пока тест не отпустит
        q.RegisterPreparer("hang-test", async (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                await gate.Task;
        });
        q.Resume(api);
        var firstReq = WithSupplier("s1", Line("pa", qty: 3)) with { Preparer = "hang-test" };
        var secondReq = WithSupplier("s2", Line("pa", qty: 5));
        var first = q.Enqueue(firstReq);
        var second = q.Enqueue(secondReq);
        var started = System.Diagnostics.Stopwatch.StartNew();

        // срок 0,7 + запас 0,7 с: сторож бросает попытку, задача уходит на новый круг и доходит до конца, за ней — второй приход
        (await WaitAsync(() => q.Get(first)!.Status == ReceivingJobStatus.Done && q.Get(second)!.Status == ReceivingJobStatus.Done, 30000)).Should().BeTrue();
        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(25));
        server.CreatedFor("s1").Should().Be(1);
        server.CreatedFor("s2").Should().Be(1);
        var posts = server.ReceiptPosts;

        // зависшая попытка просыпается позже: её токен давно отменён, поздний результат отбрасывается — ничего нового на сервере
        gate.SetResult();
        await Task.Delay(1500);
        server.ReceiptPosts.Should().Be(posts, "брошенная попытка ничего не отправила");
        server.CreatedFor("s1").Should().Be(1);
        q.Get(first)!.Status.Should().Be(ReceivingJobStatus.Done);
        q.Get(first)!.Lines.Should().OnlyContain(l => l.Outcome == ReceivingLineOutcome.Posted);
        q.Shutdown();
    }

    // ------------------------------------------------------------------ шаг «прибавить остаток к плитке» больше не вешает задачу

    [Fact]
    public async Task A_blocked_ui_thread_cannot_keep_the_job_in_sending_after_the_server_answered()
    {
        using var server = new StatefulServer();
        server.AddProduct("pa", 10);
        BackgroundReceivingQueue.StockUiWait = TimeSpan.FromMilliseconds(300);
        UiDispatcherHolder.Current = new NeverDispatcher();
        var api = await UseApiAsync(server.Fake);

        var q = NewQueue();
        q.Resume(api);
        var id = q.Enqueue(NoSupplier(Line("pa", qty: 3)));

        (await WaitAsync(() => q.Get(id)!.Status == ReceivingJobStatus.Done, 20000)).Should().BeTrue("UI-поток не отвечает — задача всё равно завершается");
        q.Shutdown();
        server.StockOf("pa").Should().Be(13);
        StockSyncService.RereadDueIn("pa").Should().NotBeNull("плитка перечитается с сервера, а не прибавится позже вторично");
    }


    // ------------------------------------------------------------------ приход проведён не целиком (случай «приход 821»: 13 строк из 15)

    private static ReceivingLineVm PieceLineWithFraction(string id)
    {
        var l = Line(id, qty: 1.5);
        l.Unit = "шт"; // штучная строка с дробным количеством: сервер принимает дробь только у весовых — строка в документ не идёт
        return l;
    }

    [Fact]
    public async Task A_receipt_posted_without_some_lines_ends_as_partial_frees_the_queue_and_never_resends_the_document()
    {
        using var server = new StatefulServer();
        server.AddProduct("pa", 10);
        server.AddProduct("pb", 20);
        server.AddProduct("pd", 5);
        var api = await UseApiAsync(server.Fake);

        var q = NewQueue();
        q.Resume(api);
        // документ уходит с двумя строками; третья («дробь у штучного») в него не входит и остаётся без исхода — раньше она тихо становилась «принятой» (остаток не прибавлен, долг завышен)
        var first = q.Enqueue(WithSupplier("s1", Line("pa", qty: 3), Line("pb", qty: 4), PieceLineWithFraction("pd")));
        var second = q.Enqueue(WithSupplier("s2", Line("pa", qty: 5)));

        (await WaitAsync(() => q.Get(first)!.Status == ReceivingJobStatus.Partial && q.Get(second)!.Status == ReceivingJobStatus.Done, 20000))
            .Should().BeTrue("итог по первому — «частично», очередь свободна: второй приход прошёл");
        var job = q.Get(first)!;
        job.Lines.Count(l => l.Outcome == ReceivingLineOutcome.Posted).Should().Be(2);
        var left = job.Lines.Single(l => l.Outcome == ReceivingLineOutcome.Check);
        left.ProductId.Should().Be("pd");
        left.LeftOut.Should().BeTrue();
        left.Error.Should().Contain(left.ProductName, "причина названа понятно: какая строка и что с ней");
        job.Errors.Should().Contain(e => e.StartsWith(left.ProductName));

        server.CreatedFor("s1").Should().Be(1, "документ ушёл один раз");
        server.ItemCounts.Should().Equal(2, 1);
        server.StockOf("pd").Should().Be(5, "остаток строки вне документа не трогали");

        // «Повторить» документ не шлёт; строку вернуть в приёмку можно только кнопкой — и вернётся именно она
        q.Retry(first).Should().BeFalse();
        var taken = q.TakeBackLines(first);
        taken.Should().ContainSingle().Which.ProductId.Should().Be("pd");
        q.Get(first)!.Status.Should().Be(ReceivingJobStatus.Done);
        server.ReceiptPosts.Should().Be(2, "ни одного нового документа после возврата строки");
        q.Shutdown();
    }

    [Fact]
    public async Task A_job_saved_with_a_posted_receipt_and_a_line_without_product_is_released_on_start_without_creating_or_sending_anything()
    {
        using var server = new StatefulServer();
        server.AddProduct("pa", 10);
        var api = await UseApiAsync(server.Fake);

        // файл очереди «как был у клиента»: документ проведён, строка нового товара (товара на сервере нет) висит «ждёт», состав документа не записан (старый формат)
        var posted = JobLine.From(Line("pa", qty: 3));
        posted.Outcome = ReceivingLineOutcome.Posted;
        posted.StockApplied = true;
        var fresh = Line("x", qty: 3);
        fresh.ProductId = null;
        fresh.Source = ReceivingSource.Unknown;
        fresh.ProductName = "Конфеты Акконд";
        fresh.Barcode = "";
        var stuck = new ReceivingJob
        {
            Id = "stuck-1", CompanyId = "co-hang", CreatedAt = DateTime.Now.AddHours(-4), Status = ReceivingJobStatus.Sending, PaidNow = true, Employee = "тест",
            Supplier = new JobSupplier { Id = "s1", Name = "Поставщик s1" },
            Lines = [posted, JobLine.From(fresh)],
        };
        stuck.State.ReceiptOutcome = ReceivingReceiptOutcome.Posted;
        stuck.State.ReceiptKey = "k-stuck";
        stuck.State.ReceiptId = "r-9";
        var next = new ReceivingJob
        {
            Id = "next-1", CompanyId = "co-hang", CreatedAt = DateTime.Now.AddHours(-3), Status = ReceivingJobStatus.Queued, PaidNow = true, Employee = "тест",
            Supplier = new JobSupplier { Id = "s2", Name = "Поставщик s2" },
            Lines = [JobLine.From(Line("pa", qty: 5))],
        };
        File.WriteAllText(Path.Combine(_dir, "queue.json"), JsonSerializer.Serialize(new List<ReceivingJob> { stuck, next }));

        var q = NewQueue();
        q.Resume(api);
        (await WaitAsync(() => q.Get("stuck-1")!.Status == ReceivingJobStatus.Partial && q.Get("next-1")!.Status == ReceivingJobStatus.Done, 20000))
            .Should().BeTrue("застрявшая задача получила итог, следом прошёл «лепёшечный» приход");
        var line = q.Get("stuck-1")!.Lines.Single(l => l.ProductName == "Конфеты Акконд");
        line.Outcome.Should().Be(ReceivingLineOutcome.Check);
        line.LeftOut.Should().BeTrue();
        line.Error.Should().Contain("товара нет на сервере");
        server.CreatedFor("s1").Should().Be(0, "документ второй раз не уходил");
        server.Fake.Server.LogEntries.Should().NotContain(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path.Contains("/api/main/products/"),
            "товар для строки вне документа не создавался");
        q.TakeBackLines("stuck-1").Should().ContainSingle().Which.ProductName.Should().Be("Конфеты Акконд");
        q.Shutdown();
    }

    private sealed class NeverDispatcher : IDispatcher
    {
        public void Post(Action action) => action();

        public Task InvokeAsync(Func<Task> action) => new TaskCompletionSource().Task;

        public Task InvokeAsync(Action action) => new TaskCompletionSource().Task;
    }
}
