using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.PhoneLink;
using NurMarketKassa.Tests.Infrastructure;
using Xunit;

namespace NurMarketKassa.Tests.Hardware;

/// <summary>2026-12-13 (мобилка без интернета): телефон без интернета добавляет НОВЫЕ товары через компьютер (кассу или программу владельца) — операции product_put / product_status протокола PhoneLink.
/// Проверяем: приём в очередь «Новые товары в фоне» (PendingProductQueue), идемпотентность по номеру операции телефона, проверка полей, подпись/ключ (через настоящий PhoneLinkServer по TCP),
/// отправку на сервер при появлении связи (подменённый сервер NurCRM), отказ сервера → статус «failed» с текстом, «Убрать» удаляет временный товар. Локальная база и настоящие данные не трогаются.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class PhoneProductViaPcTests : IDisposable
{
    private const string Create = "/api/main/products/create-manual/";
    private const string Search = "/api/main/products/warehouse-barcode/*";
    private const string Phone = "phone-test-0001";
    private const string OpId = "op-0123456789abcdef"; // 19 символов

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-phone-products-" + Guid.NewGuid().ToString("N"));
    private readonly TimeSpan[] _oldDelays = PendingProductQueue.RetryDelays;
    private readonly TimeSpan _oldPoll = PendingProductQueue.ServerPoll;
    private readonly List<string> _deleted = new();
    private readonly List<(string Name, string Barcode)> _savedTemp = new();
    private readonly List<(string Text, bool Error)> _toasts = new();
    private readonly List<PendingProductQueue> _queues = new();
    private readonly Dictionary<string, string> _existing = new(StringComparer.Ordinal);
    private int _tempCounter;

    public PhoneProductViaPcTests()
    {
        Directory.CreateDirectory(_dir);
        PendingProductQueue.DataDirOverride = _dir;
        PendingProductQueue.CompanyIdOverride = "co-phone-products";
        PendingProductQueue.RetryDelays = [TimeSpan.FromMilliseconds(400)];
        PendingProductQueue.ServerPoll = TimeSpan.FromMilliseconds(200);
        PendingProductQueue.DeleteLocalOverride = id => { lock (_deleted) _deleted.Add(id); };
        PendingProductQueue.SaveLocalOverride = (req, realId) => realId;
        PendingProductQueue.ToastOverride = (text, error) => { lock (_toasts) _toasts.Add((text, error)); };
        ServerOutageMonitor.ResetForTests();
    }

    public void Dispose()
    {
        foreach (var q in _queues.Append(PendingProductQueue.Instance))
        {
            try { Task.WhenAny(q.StopAsync(), Task.Delay(10000)).GetAwaiter().GetResult(); }
            catch { /* воркер уже остановлен */ }
        }
        ServerOutageMonitor.ResetForTests();
        PendingProductQueue.DataDirOverride = null;
        PendingProductQueue.CompanyIdOverride = null;
        PendingProductQueue.RetryDelays = _oldDelays;
        PendingProductQueue.ServerPoll = _oldPoll;
        PendingProductQueue.DeleteLocalOverride = null;
        PendingProductQueue.SaveLocalOverride = null;
        PendingProductQueue.ToastOverride = null;
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ------------------------------------------------------------------ обвязка

    private PendingProductQueue NewQueue()
    {
        var q = new PendingProductQueue();
        _queues.Add(q);
        return q;
    }

    private PhoneProductHandler NewHandler(PendingProductQueue q) => new(q,
        r =>
        {
            var id = "tmp-" + (++_tempCounter);
            lock (_savedTemp) _savedTemp.Add((r.Name, r.Barcode ?? ""));
            return id;
        },
        code => _existing.TryGetValue(code, out var name) ? name : null);

    private static PhoneLinkCall Call(string op, JsonObject body, string phone = Phone) =>
        new() { Op = op, Phone = phone, PhoneName = "Redmi Айбека", Body = body, BodyText = body.ToJsonString() };

    private static JsonObject Valid(string opId = OpId) => new()
    {
        ["op_id"] = opId,
        ["name"] = "Сахар 1 кг",
        ["barcode"] = "4601234567890",
        ["alt_barcodes"] = new JsonArray(new JsonObject { ["barcode"] = "4601234567891", ["name"] = "Мешок", ["quantity"] = 25 }),
        ["price"] = 95.5,
        ["purchase_price"] = 80,
        ["wholesale_price"] = 90,
        ["unit"] = "кг",
        ["is_weight"] = true,
        ["plu"] = 12,
        ["category"] = "Бакалея",
        ["brand"] = "Тест",
        ["description"] = "Белый",
        ["quantity"] = 0, // 2026-12-13: остаток через ПК не задаётся
        ["kind"] = "product",
    };

    private static string Str(PhoneLinkReply r, string key) => r.Extra![key]!.GetValue<string>();

    private static async Task<ICatalogApiService> LoginAsync(FakeNurCrmServer s)
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = s.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        return new CatalogApiService(api);
    }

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

    private static int Count(FakeNurCrmServer s, string method, string pathPart) =>
        s.Server.LogEntries.Count(e => e.RequestMessage.Method.Equals(method, StringComparison.OrdinalIgnoreCase) && e.RequestMessage.Path.Contains(pathPart, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ приём в очередь

    [Fact]
    public async Task Put_queues_the_product_with_all_fields_and_saves_a_temp_copy_once()
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true); // интернета у компьютера тоже нет — товар ждёт
        var q = NewQueue();
        var h = NewHandler(q);

        var reply = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);

        reply.Ok.Should().BeTrue();
        reply.Code.Should().Be("queued");
        Str(reply, "op_id").Should().Be(OpId);
        Str(reply, "state").Should().Be("queued");
        var job = q.Snapshot().Should().ContainSingle().Subject;
        job.FromPhone.Should().BeTrue();
        job.PhoneId.Should().Be(Phone);
        job.PhoneOpId.Should().Be(OpId);
        job.PhoneName.Should().Be("Redmi Айбека");
        job.TempId.Should().Be("tmp-1");
        job.Request.Name.Should().Be("Сахар 1 кг");
        job.Request.Barcode.Should().Be("4601234567890");
        job.Request.AlternateBarcodes.Should().Be("4601234567891");
        job.Request.KnownAlternateBarcodeVariants.Should().ContainSingle(a => a.Barcode == "4601234567891" && a.Name == "Мешок" && a.Quantity == 25);
        job.Request.Price.Should().Be(95.5);
        job.Request.PurchasePrice.Should().Be(80);
        job.Request.WholesalePrice.Should().Be(90);
        job.Request.MarkupPercent.Should().Be(19.38);
        job.Request.Unit.Should().Be("кг");
        job.Request.IsWeight.Should().BeTrue();
        job.Request.Plu.Should().Be(12);
        job.Request.CategoryName.Should().Be("Бакалея");
        job.Request.BrandName.Should().Be("Тест");
        job.Request.Quantity.Should().Be(0);
        job.Request.IsNew.Should().BeTrue();
        job.Request.IdempotencyKey.Should().MatchRegex("^[0-9a-f]{32}$", "ключ повтора для сервера выводится из телефона и номера операции");
        _savedTemp.Should().ContainSingle();
        h.AcceptedCount.Should().Be(1);
        // на диске
        File.ReadAllText(Path.Combine(_dir, "pending-products.json")).Should().Contain(OpId).And.Contain("phone");
    }

    [Fact]
    public async Task Same_operation_twice_creates_one_product_and_second_reply_is_duplicate()
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        var h = NewHandler(q);

        var first = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);
        var second = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);

        first.Code.Should().Be("queued");
        second.Ok.Should().BeTrue();
        second.Code.Should().Be("duplicate");
        Str(second, "state").Should().Be("queued");
        q.Snapshot().Should().HaveCount(1);
        _savedTemp.Should().HaveCount(1, "второй раз товар в каталог компьютера не пишется");
        h.AcceptedCount.Should().Be(1);

        // повтор после перезапуска программы (очередь читается с диска) — тоже не создаёт второй
        var q2 = NewQueue();
        var h2 = NewHandler(q2);
        var third = await h2.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);
        third.Code.Should().Be("duplicate");
        q2.Snapshot().Should().HaveCount(1);
    }

    [Fact]
    public async Task Concurrent_repeats_of_one_operation_create_one_product()
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        var h = NewHandler(q);
        var replies = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None))));
        replies.Count(r => r.Code == "queued").Should().Be(1);
        replies.Count(r => r.Code == "duplicate").Should().Be(7);
        q.Snapshot().Should().HaveCount(1);
        _savedTemp.Should().HaveCount(1);
    }

    [Fact]
    public async Task Operation_id_belongs_to_one_phone_another_phone_may_use_the_same_number()
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        var h = NewHandler(q);
        await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);
        var other = Valid();
        other["barcode"] = "4601234567899";
        other["alt_barcodes"] = new JsonArray();
        var reply = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, other, "phone-test-0002"), CancellationToken.None);
        reply.Code.Should().Be("queued");
        q.Snapshot().Should().HaveCount(2);
        // чужой телефон не видит состояние чужой операции
        var status = await h.HandleStatusAsync(Call(PhoneProductHandler.OpStatus, new JsonObject { ["op_id"] = OpId }, "phone-test-0003"), CancellationToken.None);
        status.Ok.Should().BeFalse();
        status.Code.Should().Be(PhoneLinkCodes.NotFound);
    }

    // ------------------------------------------------------------------ проверка полей

    [Theory]
    [InlineData("op_id", "short")]
    [InlineData("op_id", "bad op id with spaces!!")]
    [InlineData("name", "")]
    [InlineData("price", 0)]
    [InlineData("price", -5)]
    [InlineData("price", 99999999)]
    [InlineData("kind", "clothes")]
    [InlineData("quantity", -1)]
    [InlineData("purchase_price", -1)]
    [InlineData("unit", "очень-длинная-единица-измерения")]
    public async Task Invalid_fields_are_refused_and_nothing_is_queued(string field, object value)
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        var h = NewHandler(q);
        var body = Valid();
        body[field] = value is string text ? JsonValue.Create(text) : JsonValue.Create((int)value);

        var reply = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, body), CancellationToken.None);

        reply.Ok.Should().BeFalse();
        reply.Code.Should().Be(PhoneLinkCodes.BadRequest);
        reply.Msg.Should().NotBeNullOrWhiteSpace("телефон показывает причину");
        q.Snapshot().Should().BeEmpty();
        _savedTemp.Should().BeEmpty();
    }

    [Fact]
    public async Task Initial_stock_from_the_phone_is_refused_stock_comes_only_with_a_receipt()
    {
        // 2026-12-13 (аудит П-1): телефон не задаёт начальный остаток — деньги без прихода под входом ПК.
        var q = NewQueue();
        var h = NewHandler(q);
        var body = Valid();
        body["quantity"] = 10;

        var reply = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, body), CancellationToken.None);

        reply.Ok.Should().BeFalse();
        reply.Code.Should().Be(PhoneLinkCodes.BadRequest);
        reply.Extra!["invalid"]!.GetValue<string>().Should().Be("1", "телефон показывает причину, а не обходит ПК молча");
        reply.Msg.Should().Contain("приходом");
        q.Snapshot().Should().BeEmpty();
        _savedTemp.Should().BeEmpty();

        // с нулевым остатком (и без поля) товар принимается
        body["quantity"] = 0;
        (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, body), CancellationToken.None)).Code.Should().Be("queued");
    }

    [Fact]
    public async Task Queue_file_not_written_removes_the_temp_product_and_the_repeat_is_accepted()
    {
        // 2026-12-13 (аудит П-2): очередь не записалась — товар не должен остаться на ПК (иначе телефон получит «busy», а на повтор — «exists»).
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var blocker = Path.Combine(_dir, "not-a-folder");
        File.WriteAllText(blocker, "x"); // «папка» данных — файл: каталог создать нельзя, очередь не запишется
        var goodDir = _dir;
        PendingProductQueue.DataDirOverride = Path.Combine(blocker, "data");
        try
        {
            var q = NewQueue();
            var h = NewHandler(q);

            var reply = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);

            reply.Ok.Should().BeFalse();
            reply.Code.Should().Be(PhoneLinkCodes.Busy);
            _savedTemp.Should().ContainSingle("товар записывался в каталог ПК");
            _deleted.Should().Equal("tmp-1");
            q.Snapshot().Should().BeEmpty();
        }
        finally
        {
            PendingProductQueue.DataDirOverride = goodDir;
        }

        // связь с диском вернулась — тот же запрос телефона принимается как новый, а не «exists»
        var q2 = NewQueue();
        var h2 = NewHandler(q2);
        (await h2.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None)).Code.Should().Be("queued");
        q2.Snapshot().Should().ContainSingle();
    }

    [Fact]
    public async Task Too_many_alt_barcodes_and_long_name_are_refused()
    {
        var q = NewQueue();
        var h = NewHandler(q);
        var many = Valid();
        many["alt_barcodes"] = new JsonArray(Enumerable.Range(0, 21).Select(i => (JsonNode)new JsonObject { ["barcode"] = "46012345" + i.ToString("D5") }).ToArray());
        (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, many), CancellationToken.None)).Code.Should().Be(PhoneLinkCodes.BadRequest);
        var longName = Valid();
        longName["name"] = new string('Я', 201);
        (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, longName), CancellationToken.None)).Code.Should().Be(PhoneLinkCodes.BadRequest);
        q.Snapshot().Should().BeEmpty();
    }

    [Fact]
    public async Task Barcode_already_in_the_catalog_is_refused_with_the_product_name()
    {
        _existing["4601234567890"] = "Сахар Бишкек";
        var q = NewQueue();
        var h = NewHandler(q);

        var reply = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);

        reply.Ok.Should().BeFalse();
        reply.Code.Should().Be(PhoneLinkCodes.Exists);
        reply.Msg.Should().Contain("Сахар Бишкек");
        q.Snapshot().Should().BeEmpty();

        // дополнительный штрихкод тоже проверяется
        _existing.Clear();
        _existing["4601234567891"] = "Мешок сахара";
        (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None)).Code.Should().Be(PhoneLinkCodes.Exists);
    }

    [Fact]
    public async Task Service_has_no_stock_and_product_without_barcode_is_accepted()
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        var h = NewHandler(q);
        var body = new JsonObject { ["op_id"] = OpId, ["name"] = "Стрижка", ["price"] = "300,50", ["kind"] = "service", ["quantity"] = 5 };

        var reply = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, body), CancellationToken.None);

        reply.Code.Should().Be("queued");
        var req = q.Snapshot().Single().Request;
        req.Kind.Should().Be("service");
        req.Quantity.Should().Be(0, "у услуги остатка нет");
        req.Price.Should().Be(300.5);
        req.Barcode.Should().BeNull();
        req.Unit.Should().Be("шт");
    }

    [Fact]
    public async Task Queue_full_is_refused_without_saving()
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        var h = NewHandler(q);
        for (var i = 0; i < PhoneProductHandler.MaxActive; i++)
        {
            var body = new JsonObject { ["op_id"] = "op-" + i.ToString("D16"), ["name"] = "Товар " + i, ["price"] = 10 };
            (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, body), CancellationToken.None)).Code.Should().Be("queued");
        }
        var over = new JsonObject { ["op_id"] = "op-over000000000000", ["name"] = "Лишний", ["price"] = 10 };
        var reply = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, over), CancellationToken.None);
        reply.Code.Should().Be(PhoneLinkCodes.QueueFull);
        q.PhoneActiveCount.Should().Be(PhoneProductHandler.MaxActive);
    }

    // ------------------------------------------------------------------ отправка на сервер

    [Fact]
    public async Task When_the_connection_appears_the_product_goes_to_the_server_once_and_status_becomes_sent()
    {
        using var server = new FakeNurCrmServer();
        server.Server.ResetMappings();
        server.StubLogin();
        server.StubProfile();
        server.Json("GET", Search, 404, "{}");
        server.Json("POST", Create, 201, "{\"id\":\"srv-77\",\"name\":\"Сахар 1 кг\"}");
        var api = await LoginAsync(server);

        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        q.Resume(api);
        var h = NewHandler(q);
        (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None)).Code.Should().Be("queued");
        await Task.Delay(500);
        Count(server, "POST", "create-manual").Should().Be(0, "связи нет — на сервер ничего не ушло");
        Str(await h.HandleStatusAsync(Call(PhoneProductHandler.OpStatus, new JsonObject { ["op_id"] = OpId }), CancellationToken.None), "state").Should().Be("queued");

        ServerOutageMonitor.ResetForTests(); // связь вернулась
        (await WaitAsync(() => q.FindPhoneJob(Phone, OpId)?.Status == PendingProductStatus.Sent)).Should().BeTrue("программа сама отправила товар");
        await Task.Delay(400);

        Count(server, "POST", "create-manual").Should().Be(1);
        var post = server.Server.LogEntries.Single(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path.Contains("create-manual"));
        post.RequestMessage.Headers!["Idempotency-Key"].First().Should().Be(q.FindPhoneJob(Phone, OpId)!.Request.IdempotencyKey);
        var status = await h.HandleStatusAsync(Call(PhoneProductHandler.OpStatus, new JsonObject { ["op_id"] = OpId }), CancellationToken.None);
        status.Ok.Should().BeTrue();
        Str(status, "state").Should().Be("sent");
        Str(status, "product_id").Should().Be("srv-77");
        // повтор того же запроса после отправки — не создаёт второй и говорит «sent»
        var again = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);
        again.Code.Should().Be("duplicate");
        Str(again, "state").Should().Be("sent");
        Count(server, "POST", "create-manual").Should().Be(1);
        _deleted.Should().Equal("tmp-1");
    }

    [Fact]
    public async Task Server_refusal_gives_failed_status_with_text_and_removal_deletes_the_temp_product()
    {
        using var server = new FakeNurCrmServer();
        server.Server.ResetMappings();
        server.StubLogin();
        server.StubProfile();
        server.Json("GET", Search, 404, "{}");
        server.Json("POST", Create, 400, "{\"barcode\":[\"Товар с таким штрихкодом уже существует.\"]}");
        var api = await LoginAsync(server);

        var q = NewQueue();
        q.Resume(api);
        var h = NewHandler(q);
        (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None)).Code.Should().Be("queued");
        (await WaitAsync(() => q.FindPhoneJob(Phone, OpId)?.Status == PendingProductStatus.Failed)).Should().BeTrue();

        var status = await h.HandleStatusAsync(Call(PhoneProductHandler.OpStatus, new JsonObject { ["op_id"] = OpId }), CancellationToken.None);
        Str(status, "state").Should().Be("failed");
        Str(status, "error").Should().NotBeNullOrWhiteSpace();

        // «Неотправленное»: запись видна с пометкой «С телефона» и можно убрать
        var item = new ProductOutboxSource(q).Snapshot().Should().ContainSingle().Subject;
        item.Status.Should().Be(OutboxStatus.Error);
        item.Subtitle.Should().Contain("Redmi Айбека");
        item.CanRemove.Should().BeTrue();
        item.CanRetry.Should().BeTrue();
        new ProductOutboxSource(q).Remove(item.Id, "владелец").Should().BeTrue();
        _deleted.Should().Contain("tmp-1", "временный товар с телефона убирается и из каталога компьютера");
        var gone = await h.HandleStatusAsync(Call(PhoneProductHandler.OpStatus, new JsonObject { ["op_id"] = OpId }), CancellationToken.None);
        Str(gone, "state").Should().Be("unknown");
        gone.Code.Should().Be(PhoneLinkCodes.NotFound);
    }

    [Fact]
    public async Task Repeat_of_a_dismissed_operation_does_not_create_a_new_product_for_24_hours()
    {
        // 2026-12-13 (аудит П-3): после «Убрать» тот же op_id не создаёт новый товар (и после перезапуска программы тоже), через 24 ч — снова можно.
        using var server = new FakeNurCrmServer();
        server.Server.ResetMappings();
        server.StubLogin();
        server.StubProfile();
        server.Json("GET", Search, 404, "{}");
        server.Json("POST", Create, 400, "{\"barcode\":[\"Товар с таким штрихкодом уже существует.\"]}");
        var api = await LoginAsync(server);
        var q = NewQueue();
        q.Resume(api);
        var h = NewHandler(q);
        (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None)).Code.Should().Be("queued");
        (await WaitAsync(() => q.FindPhoneJob(Phone, OpId)?.Status == PendingProductStatus.Failed)).Should().BeTrue();
        q.Dismiss("tmp-1").Should().BeTrue();
        var savedBefore = _savedTemp.Count;

        var again = await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);

        again.Ok.Should().BeTrue();
        again.Code.Should().Be("duplicate");
        Str(again, "state").Should().Be("failed");
        Str(again, "error").Should().NotBeNullOrWhiteSpace();
        _savedTemp.Should().HaveCount(savedBefore, "новый товар не заводится");
        q.Snapshot().Should().BeEmpty();

        // другой номер операции — обычный новый товар
        var other = Valid("op-fedcba9876543210");
        other["barcode"] = "4601234567800";
        other["alt_barcodes"] = new JsonArray();
        (await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, other), CancellationToken.None)).Code.Should().Be("queued");

        // перезапуск программы: память об убранной операции на диске
        var q2 = NewQueue();
        var h2 = NewHandler(q2);
        (await h2.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None)).Code.Should().Be("duplicate");

        // срок вышел
        var keep = PendingProductQueue.DismissedKeep;
        PendingProductQueue.DismissedKeep = TimeSpan.Zero;
        try
        {
            var q3 = NewQueue();
            var h3 = NewHandler(q3);
            ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
            (await h3.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None)).Code.Should().Be("queued");
        }
        finally
        {
            PendingProductQueue.DismissedKeep = keep;
        }
    }

    [Fact]
    public async Task Outbox_shows_waiting_phone_product_with_phone_label()
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        var h = NewHandler(q);
        await h.HandlePutAsync(Call(PhoneProductHandler.OpPut, Valid()), CancellationToken.None);
        var item = new ProductOutboxSource(q).Snapshot().Should().ContainSingle().Subject;
        item.Kind.Should().Be(OutboxKind.NewProduct);
        item.Status.Should().Be(OutboxStatus.Waiting);
        item.Title.Should().Be("Сахар 1 кг");
        item.Subtitle.Should().Contain("Redmi Айбека");
        item.Amount.Should().Be(95.5m);
    }

    // ------------------------------------------------------------------ сервер: подпись и ключ

    private static string Line(byte[] key, string op, string phone, JsonObject body, string? nonce = null, long? ts = null)
    {
        var bodyText = body.ToJsonString();
        ts ??= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        nonce ??= PhoneLinkProtocol.Base64UrlEncode(Guid.NewGuid().ToByteArray());
        var sig = PhoneLinkProtocol.Sign(key, op, phone, ts.Value, nonce, bodyText);
        return JsonSerializer.Serialize(new { v = 1, op, phone, ts, nonce, body = bodyText, sig });
    }

    private static async Task<JsonElement> SendAsync(int port, string line)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var reply = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        return JsonDocument.Parse(reply!).RootElement.Clone();
    }

    [Fact]
    public async Task Server_accepts_only_signed_requests_from_a_paired_phone()
    {
        ServerOutageMonitor.ReportFailure("тест", "обрыв", hard: true);
        var q = NewQueue();
        var h = NewHandler(q);
        var dir = Path.Combine(AppPaths.Local, "test-phoneproducts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var pairing = new PhoneLinkPairing(dir, () => "company-1");
            using var server = new PhoneLinkServer(pairing, () => new PhoneLinkHostInfo("ПК владельца", "12345678", false), firstPort: 47890, lastPort: 47909);
            server.Start(out var error).Should().BeTrue(error);
            server.Register(PhoneProductHandler.OpPut, h.HandlePutAsync);
            server.Register(PhoneProductHandler.OpStatus, h.HandleStatusAsync);

            var key = pairing.BeginPairing();
            PhoneLinkProtocol.TryBase64UrlDecode(key, out var keyBytes).Should().BeTrue();

            // чужой телефон (не сопряжён) — отказ, товар не принят
            var stranger = await SendAsync(server.Port, Line(keyBytes, PhoneProductHandler.OpPut, "stranger-phone-0001", Valid()));
            stranger.GetProperty("ok").GetBoolean().Should().BeFalse();
            q.Snapshot().Should().BeEmpty();

            // сопряжение
            (await SendAsync(server.Port, Line(keyBytes, "hello", Phone, new JsonObject { ["name"] = "Redmi Айбека" }))).GetProperty("ok").GetBoolean().Should().BeTrue();

            // неверный ключ — bad_sig
            var wrong = await SendAsync(server.Port, Line(new byte[32], PhoneProductHandler.OpPut, Phone, Valid()));
            wrong.GetProperty("code").GetString().Should().Be(PhoneLinkCodes.BadSig);
            q.Snapshot().Should().BeEmpty();

            // верный запрос — принят, имя телефона из сопряжения
            var nonce = PhoneLinkProtocol.Base64UrlEncode(Guid.NewGuid().ToByteArray());
            var line = Line(keyBytes, PhoneProductHandler.OpPut, Phone, Valid(), nonce);
            var ok = await SendAsync(server.Port, line);
            ok.GetProperty("ok").GetBoolean().Should().BeTrue();
            ok.GetProperty("code").GetString().Should().Be("queued");
            ok.GetProperty("op_id").GetString().Should().Be(OpId);
            ok.GetProperty("state").GetString().Should().Be("queued");
            ok.TryGetProperty("sig", out _).Should().BeTrue("ответ подписан ключом телефона");
            q.Snapshot().Should().ContainSingle(j => j.PhoneName == "Redmi Айбека");

            // тот же запрос ещё раз (повтор по сети) — отклонён как replay, второго товара нет
            (await SendAsync(server.Port, line)).GetProperty("code").GetString().Should().Be(PhoneLinkCodes.Replay);
            // новая попытка того же товара (новый nonce, тот же op_id) — duplicate
            var retry = await SendAsync(server.Port, Line(keyBytes, PhoneProductHandler.OpPut, Phone, Valid()));
            retry.GetProperty("code").GetString().Should().Be("duplicate");
            q.Snapshot().Should().HaveCount(1);

            // статус
            var status = await SendAsync(server.Port, Line(keyBytes, PhoneProductHandler.OpStatus, Phone, new JsonObject { ["op_id"] = OpId }));
            status.GetProperty("ok").GetBoolean().Should().BeTrue();
            status.GetProperty("state").GetString().Should().Be("queued");

            // отключённый телефон больше не может добавлять товары
            pairing.Revoke(Phone).Should().BeTrue();
            var revoked = await SendAsync(server.Port, Line(keyBytes, PhoneProductHandler.OpPut, Phone, Valid("op-another0123456789")));
            revoked.GetProperty("code").GetString().Should().Be(PhoneLinkCodes.Revoked);
            q.Snapshot().Should().HaveCount(1);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* не мешает */ }
        }
    }
}
