using System.Net.Http;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-20 (кусок B плана «Мясо по тушам»): создание туши на сервере — тело POST api/main/carcasses/, Idempotency-Key, разбор ответа и ошибок. Сервер подставной (<see cref="MeatCarcassCreate.SendOverride"/>).
/// Вес и деньги — строками с точкой; части без количества шлются как {product}; вид — в title; деньги: cash/transfer — cashbox_id (+shift из ящика), debt — без кассы, prepayment — paid_amount и срок.</summary>
[Collection("UserPreferences")] // 2026-12-20: меняет язык — по правилу SharedStateIsolationTests только в коллекции без параллельности
public sealed class MeatCarcassCreateTests : IDisposable
{
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;
    private readonly List<(HttpMethod Method, string Path, JsonElement Body, IReadOnlyDictionary<string, string>? Headers)> _calls = [];

    private readonly string _pendingFile = Path.Combine(Path.GetTempPath(), "nm-carcass-pending-" + Guid.NewGuid().ToString("N") + ".json");

    public MeatCarcassCreateTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        MeatCarcassCreate.SendOverride = null;
        MeatCarcassCreate.PendingFileOverride = _pendingFile; // 2026-12-21: попытки без ответа лежат на диске — тесты пишут в свой временный файл
        MeatCarcassCreate.ResetPendingForTests();
        MeatCarcassCreate.CompanyIdProbe = () => "co-1";
    }

    public void Dispose()
    {
        MeatCarcassCreate.SendOverride = null;
        MeatCarcassCreate.ResetPendingForTests();
        MeatCarcassCreate.PendingFileOverride = null;
        if (File.Exists(_pendingFile))
            File.Delete(_pendingFile);
        UserPreferences.Instance.Language = _savedLanguage;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static ApiException Refusal(int status, string body) => new("сервер отказал", status, Json(body));

    private void Server(params Func<JsonElement>[] answers)
    {
        var queue = new Queue<Func<JsonElement>>(answers);
        MeatCarcassCreate.SendOverride = (method, path, body, headers, _) =>
        {
            _calls.Add((method, path, Json(JsonSerializer.Serialize(body)), headers));
            return Task.FromResult(queue.Count > 0 ? queue.Dequeue()() : Json("{}"));
        };
    }

    private static Func<JsonElement> Throws(Exception ex) => () => throw ex;

    private static MeatCarcassCreateRequest Request(string payment = "cash", string? cashbox = "cb-1", string? shift = null, decimal paid = 0, DateTime? due = null, params MeatCarcassCreatePart[] parts) =>
        new("sup-1", "Бык — Чуйская", 450m, 520m, new DateTime(2026, 12, 20), parts.Length > 0 ? parts : [new("p-1"), new("p-2")], payment, paid, due, cashbox, shift);

    // ------------------------------------------------------------------ тело запроса

    [Fact]
    public void Body_has_weight_price_title_date_and_parts_without_qty()
    {
        var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(Request())));

        body.GetProperty("supplier").GetString().Should().Be("sup-1");
        body.GetProperty("weight").GetString().Should().Be("450.000");
        body.GetProperty("price_per_kg").GetString().Should().Be("520.00");
        body.GetProperty("title").GetString().Should().Be("Бык — Чуйская");
        body.GetProperty("date").GetString().Should().Be("2026-12-20");
        body.GetProperty("payment_type").GetString().Should().Be("cash");
        var parts = body.GetProperty("parts").EnumerateArray().ToList();
        parts.Should().HaveCount(2);
        parts[0].GetProperty("product").GetString().Should().Be("p-1");
        parts.Any(p => p.TryGetProperty("qty", out _) || p.TryGetProperty("price", out _)).Should().BeFalse("у частей количества нет: всё списывается с веса туши");
        body.TryGetProperty("total", out _).Should().BeFalse("шлётся цена за кг, сумму считает сервер");
    }

    [Fact]
    public void A_part_with_a_weight_sends_qty_and_one_without_does_not()
    {
        var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(Request(parts: [new("p-1", 12.5m), new("p-2")]))));

        var parts = body.GetProperty("parts").EnumerateArray().ToList();
        parts[0].GetProperty("qty").GetString().Should().Be("12.500");
        parts[1].TryGetProperty("qty", out _).Should().BeFalse();
    }

    [Fact]
    public void Cash_from_the_drawer_sends_cashbox_and_shift_and_no_paid_amount()
    {
        var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(Request("cash", "cb-pos", "shift-9"))));

        body.GetProperty("cashbox_id").GetString().Should().Be("cb-pos");
        body.GetProperty("shift").GetString().Should().Be("shift-9");
        body.TryGetProperty("paid_amount", out _).Should().BeFalse();
        body.TryGetProperty("first_due_date", out _).Should().BeFalse();
    }

    [Fact]
    public void Transfer_sends_the_company_cashbox_without_shift()
    {
        var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(Request("transfer", "cb-bank"))));

        body.GetProperty("payment_type").GetString().Should().Be("transfer");
        body.GetProperty("cashbox_id").GetString().Should().Be("cb-bank");
        body.TryGetProperty("shift", out _).Should().BeFalse();
    }

    [Fact]
    public void Debt_has_a_due_date_and_no_cashbox_or_paid_amount()
    {
        var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(Request("debt", "cb-1", "s-1", due: new DateTime(2027, 1, 19)))));

        body.GetProperty("payment_type").GetString().Should().Be("debt");
        body.GetProperty("first_due_date").GetString().Should().Be("2027-01-19");
        body.TryGetProperty("cashbox_id", out _).Should().BeFalse("при долге деньги не уходят");
        body.TryGetProperty("shift", out _).Should().BeFalse();
        body.TryGetProperty("paid_amount", out _).Should().BeFalse();
    }

    [Fact]
    public void Prepayment_sends_the_paid_amount_the_due_date_and_the_cashbox()
    {
        var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(Request("prepayment", "cb-1", paid: 100000.5m, due: new DateTime(2027, 1, 19)))));

        body.GetProperty("paid_amount").GetString().Should().Be("100000.50");
        body.GetProperty("first_due_date").GetString().Should().Be("2027-01-19");
        body.GetProperty("cashbox_id").GetString().Should().Be("cb-1");
    }

    [Fact]
    public void Weight_and_price_use_a_dot_whatever_the_culture()
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
            var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(Request() with { WeightKg = 212.345m, PricePerKg = 480.5m })));

            body.GetProperty("weight").GetString().Should().Be("212.345");
            body.GetProperty("price_per_kg").GetString().Should().Be("480.50");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }

    // ------------------------------------------------------------------ отправка и ключ

    [Fact]
    public async Task Create_posts_to_the_carcasses_url_with_the_given_idempotency_key_and_reads_the_number()
    {
        Server(() => Json("""{"id":"c-77","number":"12","label":"Бык — Чуйская","status":"open","purchase":{"id":"r-1"}}"""));

        var outcome = await MeatCarcassCreate.CreateAsync(Request(), "key-1");

        outcome.Ok.Should().BeTrue();
        outcome.Number.Should().Be("12");
        outcome.CarcassId.Should().Be("c-77");
        MeatCarcassCreate.CreatedText(outcome.Number).Should().Be("Туша №12 создана");
        _calls.Should().ContainSingle();
        _calls[0].Method.Should().Be(HttpMethod.Post);
        _calls[0].Path.Should().Be("api/main/carcasses/");
        _calls[0].Headers!["Idempotency-Key"].Should().Be("key-1");
    }

    [Fact]
    public async Task A_numeric_number_in_the_answer_is_read_too()
    {
        Server(() => Json("""{"number":7}"""));

        (await MeatCarcassCreate.CreateAsync(Request(), "k")).Number.Should().Be("7");
    }

    // ------------------------------------------------------------------ 2026-12-22 (ревью В-1): сверка суммы закупки из ответа

    private static MeatCarcassCreateRequest BySum(decimal total) => Request() with { PricePerKg = Math.Round(total / 450m, 4), Total = total };

    [Fact]
    public async Task By_sum_a_different_purchase_total_in_the_answer_gives_a_warning_but_the_carcass_is_created()
    {
        Server(() => Json("""{"id":"c-1","number":"3","purchase":{"id":"r-1","total":"230000.00"}}"""));

        var outcome = await MeatCarcassCreate.CreateAsync(BySum(234000m), "k");

        outcome.Ok.Should().BeTrue();
        outcome.SumWarning.Should().Contain(MoneyText.Som(230000m)).And.Contain(MoneyText.Som(234000m)).And.Contain("вебе");
    }

    [Fact]
    public async Task By_sum_the_same_total_or_price_within_rounding_gives_no_warning_and_a_kopeck_off_total_warns()
    {
        // 2026-12-22 (#0015a): ответ 201 — purchase = {weight, price_per_kg (4 знака), total (2 знака)}
        Server(() => Json("""{"id":"c-1","purchase":{"weight":"450.000","price_per_kg":"520.0000","total":"234000.00"}}"""), () => Json("""{"id":"c-2","weight":"450.000","price_per_kg":"520.00"}"""),
            () => Json("""{"id":"c-3","purchase":{"price_per_kg":"520.0022"}}"""), () => Json("""{"id":"c-4","purchase":{"total":"234000.40"}}"""));

        (await MeatCarcassCreate.CreateAsync(BySum(234000m), "k")).SumWarning.Should().BeEmpty();
        (await MeatCarcassCreate.CreateAsync(BySum(234001m), "k")).SumWarning.Should().BeEmpty("цена 520,00 × 450 = 234 000 — округление цены до копеек, не ошибка");
        (await MeatCarcassCreate.CreateAsync(BySum(234001m), "k")).SumWarning.Should().BeEmpty();
        (await MeatCarcassCreate.CreateAsync(BySum(234000m), "k")).SumWarning.Should().NotBeEmpty("сервер пишет ровно total — расхождение больше копейки уже ошибка");
    }

    [Fact]
    public async Task By_sum_an_answer_without_sum_and_price_warns_and_by_price_it_stays_silent()
    {
        Server(() => Json("""{"id":"c-1","number":"3","purchase":{"id":"r-1"}}"""), () => Json("""{"id":"c-2","number":"4","purchase":{"id":"r-2"}}"""));

        (await MeatCarcassCreate.CreateAsync(BySum(234000m), "k")).SumWarning.Should().Contain("не сообщил");
        (await MeatCarcassCreate.CreateAsync(Request(), "k")).SumWarning.Should().BeEmpty("по цене сервер получил ту же цену — проверять нечего");
    }

    [Fact]
    public async Task By_price_a_wrong_price_in_the_answer_warns()
    {
        Server(() => Json("""{"id":"c-1","price_per_kg":"52.00","weight":"450"}"""));

        (await MeatCarcassCreate.CreateAsync(Request(), "k")).SumWarning.Should().Contain(MoneyText.Som(23400m)).And.Contain(MoneyText.Som(234000m));
    }

    [Fact]
    public void By_sum_the_body_and_signature_are_unchanged_total_only_so_old_attempt_keys_stay_valid()
    {
        var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(BySum(234000m))));

        body.GetProperty("total").GetString().Should().Be("234000.00");
        body.TryGetProperty("price_per_kg", out _).Should().BeFalse("подпись = тело: price_per_kg рядом с total сменил бы ключ у старых попыток на диске");
        MeatCarcassCreate.Signature(BySum(234000m)).Should().Be(
            """{"supplier":"sup-1","weight":"450.000","total":"234000.00","parts":[{"product":"p-1"},{"product":"p-2"}],"payment_type":"cash","date":"2026-12-20","title":"\u0411\u044B\u043A \u2014 \u0427\u0443\u0439\u0441\u043A\u0430\u044F","cashbox_id":"cb-1"}""");
    }

    /// <summary>Как окно: ключ попытки → запрос → итог запоминается (Settle).</summary>
    private static async Task<MeatCarcassCreateOutcome> Attempt(MeatCarcassCreateRequest request)
    {
        var key = MeatCarcassCreate.BeginAttempt(request)!; // 2026-12-21: ключ на диске до отправки, как в окне
        var outcome = await MeatCarcassCreate.CreateAsync(request, key);
        MeatCarcassCreate.Settle(request, key, outcome);
        return outcome;
    }

    /// <summary>2026-12-21 (аудит, деньги): ключ записан на диск ДО отправки; «перезапуск» посреди запроса — тот же ключ; после ответа запись снята.</summary>
    [Fact]
    public async Task The_key_is_written_to_disk_before_the_request_is_sent_and_reused_after_a_restart()
    {
        var request = Request();
        string? keyOnDiskDuringSend = null;
        MeatCarcassCreate.SendOverride = (_, _, _, headers, _) =>
        {
            // запрос «завис»: к этому моменту ключ уже должен лежать в файле
            keyOnDiskDuringSend = MeatCarcassCreate.LastUnanswered()?.Key;
            File.Exists(_pendingFile).Should().BeTrue("запись сделана до отправки");
            _calls.Add((HttpMethod.Post, "", Json("{}"), headers));
            throw new HttpRequestException("обрыв");
        };
        var key = MeatCarcassCreate.BeginAttempt(request)!;
        var outcome = await MeatCarcassCreate.CreateAsync(request, key);

        keyOnDiskDuringSend.Should().Be(key);
        outcome.Result.Should().Be(MeatCarcassCreateResult.NoAnswer);

        // «процесс убит» до Settle: в памяти ничего нет, файл остался — тот же набор полей получает тот же ключ
        MeatCarcassCreate.HasUnanswered(Request()).Should().BeTrue();
        MeatCarcassCreate.LastUnanswered()!.Value.Key.Should().Be(key);
        MeatCarcassCreate.BeginAttempt(Request()).Should().Be(key, "после перезапуска ключ тот же");
        MeatCarcassCreate.BeginAttempt(Request() with { WeightKg = 451m }).Should().NotBe(key, "другое содержимое — другая туша");
    }

    [Fact]
    public async Task The_record_written_before_sending_is_removed_after_a_success_and_after_a_definite_refusal()
    {
        Server(() => Json("""{"number":"5"}"""), Throws(Refusal(400, """{"code":"parts_exceed_weight"}""")));

        var ok = Request();
        var key = MeatCarcassCreate.BeginAttempt(ok)!;
        File.Exists(_pendingFile).Should().BeTrue();
        MeatCarcassCreate.Settle(ok, key, await MeatCarcassCreate.CreateAsync(ok, key));
        MeatCarcassCreate.LastUnanswered().Should().BeNull("создано — запись снята");
        File.Exists(_pendingFile).Should().BeFalse();

        var refused = Request() with { WeightKg = 460m };
        var key2 = MeatCarcassCreate.BeginAttempt(refused)!;
        MeatCarcassCreate.HasUnanswered(refused).Should().BeTrue();
        MeatCarcassCreate.Settle(refused, key2, await MeatCarcassCreate.CreateAsync(refused, key2));
        MeatCarcassCreate.HasUnanswered(refused).Should().BeFalse("отказ по существу — ключ забыт");
    }

    [Fact]
    public async Task A_retry_of_the_same_attempt_reuses_the_key_but_a_new_attempt_gets_a_new_one()
    {
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""), () => Json("""{"number":"6"}"""));
        var request = Request();

        var first = await Attempt(request);
        var retry = await Attempt(request);
        var fresh = await Attempt(request);

        first.Result.Should().Be(MeatCarcassCreateResult.NoAnswer);
        retry.Ok.Should().BeTrue();
        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"], "повтор после обрыва идёт с тем же ключом");
        _calls[2].Headers!["Idempotency-Key"].Should().NotBe(_calls[0].Headers!["Idempotency-Key"], "после ответа сервера следующая попытка новая");
        fresh.Ok.Should().BeTrue();
    }

    [Fact]
    public async Task The_key_survives_closing_the_window_the_same_content_gets_the_same_key_other_content_a_new_one()
    {
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""), () => Json("""{"number":"6"}"""));
        var request = Request();
        await Attempt(request);

        // «окно закрыли и открыли снова»: запрос собран заново, но содержимое то же
        var again = Request();
        MeatCarcassCreate.HasUnanswered(again).Should().BeTrue("туша могла создаться");
        await Attempt(again);
        var other = Request() with { WeightKg = 451m };
        MeatCarcassCreate.HasUnanswered(other).Should().BeFalse();
        await Attempt(other);

        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"], "тот же ключ, пока сервер не ответил");
        _calls[2].Headers!["Idempotency-Key"].Should().NotBe(_calls[0].Headers!["Idempotency-Key"], "другое содержимое — другая туша");
        MeatCarcassCreate.HasUnanswered(again).Should().BeFalse("после ответа ключ забыт");
    }

    [Fact]
    public async Task An_unanswered_attempt_is_written_to_disk_and_survives_a_restart()
    {
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""));
        var request = Request() with { SupplierName = "Альфа" };
        await Attempt(request);

        File.Exists(_pendingFile).Should().BeTrue("после «нет ответа» попытка записана на диск");
        // «перезапуск кассы»: в памяти ничего нет, всё читается из файла — тот же ключ и тот же запрос
        MeatCarcassCreate.HasUnanswered(Request()).Should().BeTrue();
        var pending = MeatCarcassCreate.LastUnanswered()!.Value;
        pending.Key.Should().Be(_calls[0].Headers!["Idempotency-Key"]);
        pending.Request.SupplierName.Should().Be("Альфа");
        pending.Request.Parts.Select(p => p.ProductId).Should().Equal("p-1", "p-2");
        await Attempt(Request());
        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"], "после перезапуска тот же ключ — сервер не создаст вторую тушу");

        File.Exists(_pendingFile).Should().BeFalse("сервер ответил — запись снята вместе с файлом");
    }

    // 2026-12-21 (ревью денег В-3): срок записи — 7 суток, как Idempotency-Key на сервере (было 6 часов).
    [Fact]
    public async Task An_attempt_older_than_seven_days_is_dropped()
    {
        var now = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        MeatCarcassCreate.UtcNow = () => now;
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""));
        await Attempt(Request());
        MeatCarcassCreate.LastUnanswered().Should().NotBeNull();

        now = now.AddHours(12);
        MeatCarcassCreate.HasUnanswered(Request()).Should().BeTrue("утром после вечерней попытки ключ ещё помнится");
        now = now.AddDays(6.9).AddHours(-12);
        MeatCarcassCreate.HasUnanswered(Request()).Should().BeTrue();
        now = now.AddDays(0.2);
        MeatCarcassCreate.HasUnanswered(Request()).Should().BeFalse("через 7 суток запись считается устаревшей (сервер ключ уже забыл)");
        MeatCarcassCreate.LastUnanswered().Should().BeNull();
        await Attempt(Request());
        _calls[1].Headers!["Idempotency-Key"].Should().NotBe(_calls[0].Headers!["Idempotency-Key"]);
    }

    /// <summary>2026-12-21 (ревью денег В-3): повтор через 6–7 суток уходит с тем же ключом — сервер вернёт прежнюю тушу, а не создаст вторую.</summary>
    [Fact]
    public async Task A_retry_after_six_and_a_half_days_uses_the_same_key()
    {
        var now = new DateTime(2026, 12, 21, 20, 0, 0, DateTimeKind.Utc);
        MeatCarcassCreate.UtcNow = () => now;
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""));
        await Attempt(Request());

        now = now.AddDays(6.5);
        MeatCarcassCreate.LastUnanswered().Should().NotBeNull("окно покажет «Повторить ту же»");
        (await Attempt(Request())).Result.Should().Be(MeatCarcassCreateResult.Created);
        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"]);
    }

    /// <summary>2026-12-21 (ревью денег Н-7): кассу убили посреди запроса — запись на диске уже «могла создаться»: после запуска отказ «нет права» ключ не снимает;
    /// а первый отказ по существу в том же процессе (до этого попыток без ответа не было) по-прежнему снимает.</summary>
    [Fact]
    public async Task A_record_in_flight_is_marked_maybe_created_on_disk()
    {
        var request = Request();
        var key = MeatCarcassCreate.BeginAttempt(request)!;
        File.ReadAllText(_pendingFile).Should().Contain("\"MaybeCreated\": true", "запрос уходит — туша могла создаться");

        // «перезапуск»: память процесса о попытке потеряна, на диске — запись «в полёте»
        MeatCarcassCreate.ResetInFlightForTests();
        Server(Throws(Refusal(403, """{"code":"permission_denied"}""")));
        var again = MeatCarcassCreate.BeginAttempt(request)!;
        again.Should().Be(key);
        MeatCarcassCreate.Settle(request, again, await MeatCarcassCreate.CreateAsync(request, again));
        MeatCarcassCreate.HasUnanswered(request).Should().BeTrue("после убитой попытки «нет права» другого человека ключ не снимает");

        // в одном процессе первая попытка и отказ по существу — ключ снят, как раньше
        var other = Request() with { WeightKg = 470m };
        Server(Throws(Refusal(403, """{"code":"permission_denied"}""")));
        (await Attempt(other)).Result.Should().Be(MeatCarcassCreateResult.Denied);
        MeatCarcassCreate.HasUnanswered(other).Should().BeFalse();
    }

    /// <summary>2026-12-22 (аудит №2, Б-5): срок записи — 7 суток от ПЕРВОЙ отправки этим ключом; повтор без ответа срок не продлевает (сервер помнит ключ от первой отправки).</summary>
    [Fact]
    public async Task A_retry_does_not_extend_the_seven_days_counted_from_the_first_send()
    {
        var now = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        MeatCarcassCreate.UtcNow = () => now;
        Server(Throws(new HttpRequestException("обрыв")), Throws(new HttpRequestException("обрыв")));
        await Attempt(Request()); // день 0: таймаут, туша могла создаться

        now = now.AddDays(5);
        (await Attempt(Request())).Result.Should().Be(MeatCarcassCreateResult.NoAnswer); // день 5: снова без ответа
        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"]);

        now = now.AddDays(2.2); // 7,2 суток от первой отправки
        MeatCarcassCreate.HasUnanswered(Request()).Should().BeFalse("срок считается от первой отправки, повтор на 5-й день его не продлил");
    }

    /// <summary>2026-12-22 (аудит №2, Б-6): деловой отказ (400/409) на ПОВТОР после попытки без ответа не снимает ключ — первая попытка могла создать тушу; следующая уйдёт с тем же ключом.</summary>
    [Fact]
    public async Task A_business_refusal_on_a_retry_after_no_answer_keeps_the_key()
    {
        Server(Throws(new HttpRequestException("обрыв")), Throws(Refusal(400, """{"code":"parts_exceed_weight"}""")), Throws(Refusal(409, """{"code":"supplier_inactive","detail":"Поставщик отключён"}""")),
            () => Json("""{"number":"7"}"""));
        var request = Request();

        (await Attempt(request)).Result.Should().Be(MeatCarcassCreateResult.NoAnswer);
        (await Attempt(request)).Ok.Should().BeFalse();
        MeatCarcassCreate.HasUnanswered(request).Should().BeTrue("отказ на повтор ничего не доказывает про первую попытку");
        (await Attempt(request)).Ok.Should().BeFalse();
        MeatCarcassCreate.HasUnanswered(request).Should().BeTrue();
        (await Attempt(request)).Ok.Should().BeTrue();

        _calls.Select(c => c.Headers!["Idempotency-Key"]).Distinct().Should().ContainSingle("все повторы — тем же ключом, второй туши не будет");
        MeatCarcassCreate.HasUnanswered(request).Should().BeFalse("«создано» — ключ снят");
    }

    [Fact]
    public async Task A_broken_pending_file_does_not_break_creating_a_carcass()
    {
        File.WriteAllText(_pendingFile, "{ это не json");
        Server(() => Json("""{"number":"5"}"""));

        var outcome = await Attempt(Request());

        outcome.Ok.Should().BeTrue();
        MeatCarcassCreate.LastUnanswered().Should().BeNull();
    }

    [Fact]
    public void The_title_is_split_back_into_kind_and_name()
    {
        MeatCarcassCreate.ParseTitle("Бык — Чуйская").Should().Be(("bull", "", "Чуйская"));
        MeatCarcassCreate.ParseTitle("Зубр — Алатау — 2").Should().Be(("other", "Зубр", "Алатау — 2"), "неизвестный вид — «Другое» со своим текстом; тире в названии остаётся");
        MeatCarcassCreate.ParseTitle("Просто название").Should().Be(("", "", "Просто название"));
        MeatCarcassCreate.ParseTitle("  ").Should().Be(("", "", ""));
    }

    [Fact]
    public async Task A_different_order_of_parts_gets_the_same_key()
    {
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""));
        var request = Request(parts: [new("p-1"), new("p-2"), new("p-3")]);
        await Attempt(request);

        var shuffled = Request(parts: [new("p-3"), new("p-1"), new("p-2")]);
        MeatCarcassCreate.Signature(shuffled).Should().Be(MeatCarcassCreate.Signature(request));
        await Attempt(shuffled);

        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"], "порядок выбора частей — не другая туша");
    }

    [Fact]
    public async Task A_different_shift_gets_the_same_key()
    {
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""));
        await Attempt(Request(shift: "shift-1"));

        var next = Request(shift: "shift-2");
        MeatCarcassCreate.Signature(next).Should().Be(MeatCarcassCreate.Signature(Request(shift: "shift-1")), "смена в подпись не входит");
        MeatCarcassCreate.Signature(next).Should().NotContain("shift");
        await Attempt(next);

        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"]);
    }

    [Fact]
    public async Task The_last_unanswered_attempt_is_available_for_the_warning_and_forgotten_after_an_answer()
    {
        MeatCarcassCreate.LastUnanswered().Should().BeNull();
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""));
        var request = Request() with { SupplierName = "Альфа" };
        await Attempt(request);

        var pending = MeatCarcassCreate.LastUnanswered();
        pending.Should().NotBeNull();
        pending!.Value.Request.Should().BeEquivalentTo(request, "запрос прочитан с диска без потерь");
        pending.Value.Key.Should().Be(_calls[0].Headers!["Idempotency-Key"]);
        MeatCarcassCreate.PendingWarningText(request).Should().Contain("Альфа").And.Contain("450").And.Contain("могла создаться");

        await Attempt(request);
        MeatCarcassCreate.LastUnanswered().Should().BeNull("сервер ответил — предупреждать не о чем");
    }

    [Fact]
    public async Task A_company_change_and_logout_forget_the_unanswered_attempts()
    {
        Server(Throws(new HttpRequestException("обрыв")));
        await Attempt(Request());
        MeatCarcassCreate.LastUnanswered().Should().NotBeNull();

        var raise = typeof(CompanyInfoService).GetMethod("RaiseCompanyChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        raise.Invoke(null, ["co-1"]);
        MeatCarcassCreate.LastUnanswered().Should().NotBeNull("первая загрузка той же компании после запуска — своя попытка остаётся");
        raise.Invoke(null, ["other-company"]);
        MeatCarcassCreate.LastUnanswered().Should().BeNull("другая компания — чужая попытка не подставляется");

        Server(Throws(new HttpRequestException("обрыв")));
        await Attempt(Request());
        MeatCarcassCreate.ClearPending(); // то же вызывает выход (LogoutAsync)
        MeatCarcassCreate.HasUnanswered(Request()).Should().BeFalse();
    }

    private sealed class MemoryStore : NurMarketKassa.Core.Contracts.IAuthSessionManager
    {
        public Task SaveSessionAsync(NurMarketKassa.Core.Contracts.UserSession session) => Task.CompletedTask;
        public Task<NurMarketKassa.Core.Contracts.UserSession?> LoadSessionAsync() => Task.FromResult<NurMarketKassa.Core.Contracts.UserSession?>(null);
        public Task ClearSessionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>2026-12-21 (проверка): выход кассира НЕ стирает попытки без ответа — иначе другой кассир заведёт ту же тушу с новым ключом (вторая туша и долг).</summary>
    [Fact]
    public async Task Logout_keeps_the_unanswered_attempt_so_the_next_cashier_reuses_the_key()
    {
        Server(Throws(new HttpRequestException("обрыв")), () => Json("""{"number":"5"}"""));
        await Attempt(Request());
        var key = MeatCarcassCreate.LastUnanswered()!.Value.Key;

        var auth = new OnlineOfflineAuthenticationService(new AuthApiService(new NurMarketApiClient(new NurMarketKassa.Configuration.AppSettings { ApiBaseUrl = "http://127.0.0.1:1" })), new MemoryStore());
        await auth.LogoutAsync();

        MeatCarcassCreate.HasUnanswered(Request()).Should().BeTrue("после выхода запись осталась");
        await Attempt(Request());
        _calls[1].Headers!["Idempotency-Key"].Should().Be(key, "другой кассир той же компании шлёт тот же ключ — второй туши не будет");
    }

    /// <summary>2026-12-21 (проверка): запись без компании (касса стартовала при медленном сервере) не стирается событием CompanyChanged, а получает текущую компанию; чужая — стирается.</summary>
    [Fact]
    public async Task An_entry_without_a_company_is_adopted_by_the_first_company_event_not_erased()
    {
        MeatCarcassCreate.CompanyIdProbe = () => null; // компания ещё не загружена
        Server(Throws(new HttpRequestException("обрыв")));
        await Attempt(Request());
        MeatCarcassCreate.LastUnanswered().Should().NotBeNull();

        var raise = typeof(CompanyInfoService).GetMethod("RaiseCompanyChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        raise.Invoke(null, ["co-1"]);
        MeatCarcassCreate.LastUnanswered().Should().NotBeNull("запись без компании усыновлена, а не стёрта");
        raise.Invoke(null, ["co-1"]);
        MeatCarcassCreate.LastUnanswered().Should().NotBeNull("та же компания — запись остаётся");
        raise.Invoke(null, ["other-company"]);
        MeatCarcassCreate.LastUnanswered().Should().BeNull("после усыновления запись чужой компании стирается как обычно");
    }

    /// <summary>2026-12-21 (проверка): ключ не записался на диск — запрос на сервер не уходит, касса показывает понятную ошибку.</summary>
    [Fact]
    public void When_the_key_cannot_be_saved_to_disk_no_key_is_given_and_the_text_is_in_all_languages()
    {
        MeatCarcassCreate.FailSaveForTests = true;
        MeatCarcassCreate.BeginAttempt(Request()).Should().BeNull("не записали — не отправляем");
        MeatCarcassCreate.FailSaveForTests = false;

        // настоящий сбой записи: вместо файла — папка с тем же именем
        var blocked = Path.Combine(Path.GetTempPath(), "nm-carcass-blocked-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(blocked);
        MeatCarcassCreate.PendingFileOverride = blocked;
        try
        {
            MeatCarcassCreate.BeginAttempt(Request()).Should().BeNull();
        }
        finally
        {
            MeatCarcassCreate.PendingFileOverride = _pendingFile;
            Directory.Delete(blocked, true);
        }
        MeatCarcassCreate.BeginAttempt(Request()).Should().NotBeNull("на нормальном диске ключ выдан");

        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            MeatCarcassCreate.NotSavedText().Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public async Task After_a_definite_refusal_the_key_is_forgotten()
    {
        Server(Throws(Refusal(400, """{"code":"parts_exceed_weight"}""")), () => Json("""{"number":"1"}"""));
        var request = Request();

        await Attempt(request);
        await Attempt(request);

        _calls[1].Headers!["Idempotency-Key"].Should().NotBe(_calls[0].Headers!["Idempotency-Key"]);
    }

    [Fact]
    public async Task A_business_409_with_a_code_is_a_refusal_not_an_unknown_outcome()
    {
        Server(Throws(new ApiException("Туша с таким номером уже есть", 409, Json("""{"code":"carcass_number_taken"}"""))), () => Json("""{"number":"2"}"""));
        var request = Request();

        var outcome = await Attempt(request);
        await Attempt(request);

        outcome.Result.Should().Be(MeatCarcassCreateResult.Failed);
        outcome.Message.Should().Be("Туша с таким номером уже есть");
        MeatCarcassCreate.HasUnanswered(request).Should().BeFalse("окно не блокируется навсегда");
        _calls[1].Headers!["Idempotency-Key"].Should().NotBe(_calls[0].Headers!["Idempotency-Key"]);
    }

    [Theory]
    [InlineData("""{"code":"in_progress"}""")]
    [InlineData("""{}""")]
    public async Task A_409_that_means_still_running_or_has_no_code_stays_unknown(string body)
    {
        Server(Throws(Refusal(409, body)));

        var outcome = await Attempt(Request());

        outcome.Result.Should().Be(MeatCarcassCreateResult.NoAnswer);
        MeatCarcassCreate.HasUnanswered(Request()).Should().BeTrue();
    }

    [Fact]
    public async Task No_answer_resets_the_carcass_list_cache()
    {
        ServerCarcasses.ResetForTests();
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerCarcasses.SetForTests([]);
        try
        {
            Server(Throws(new HttpRequestException("обрыв")));

            await Attempt(Request());

            ServerCarcasses.NeedsRefresh.Should().BeTrue("туша могла создаться — список перечитать");
        }
        finally
        {
            ServerCarcasses.ResetForTests();
        }
    }

    [Fact]
    public void A_shift_without_a_cashbox_is_not_sent()
    {
        var body = Json(JsonSerializer.Serialize(MeatCarcassCreate.Body(Request("cash", cashbox: null, shift: "shift-9"))));

        body.TryGetProperty("shift", out _).Should().BeFalse("смена без cashbox_id недопустима");
        body.TryGetProperty("cashbox_id", out _).Should().BeFalse();
    }

    [Fact]
    public async Task A_successful_create_resets_the_carcass_list_cache()
    {
        ServerCarcasses.ResetForTests();
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerCarcasses.SetForTests([]);
        try
        {
            ServerCarcasses.NeedsRefresh.Should().BeFalse("список только что загружен");
            Server(() => Json("""{"number":"3"}"""));

            await MeatCarcassCreate.CreateAsync(Request(), "k");

            ServerCarcasses.NeedsRefresh.Should().BeTrue("после создания список туш надо перечитать");
        }
        finally
        {
            ServerCarcasses.ResetForTests();
        }
    }

    // ------------------------------------------------------------------ ошибки

    [Fact]
    public async Task Parts_exceeding_the_weight_gets_a_clear_text()
    {
        Server(Throws(Refusal(400, """{"code":"parts_exceed_weight"}""")));

        var outcome = await MeatCarcassCreate.CreateAsync(Request(), "k");

        outcome.Result.Should().Be(MeatCarcassCreateResult.PartsExceedWeight);
        outcome.Message.Should().Contain("Вес частей больше веса туши");
    }

    [Fact]
    public async Task Permission_denied_and_module_disabled_are_told_apart()
    {
        Server(Throws(Refusal(403, """{"code":"permission_denied"}""")), Throws(Refusal(403, """{"code":"carcasses_disabled"}""")));

        var denied = await MeatCarcassCreate.CreateAsync(Request(), "k");
        var disabled = await MeatCarcassCreate.CreateAsync(Request(), "k");

        denied.Result.Should().Be(MeatCarcassCreateResult.Denied);
        denied.Message.Should().Contain("Нет права создавать туши");
        disabled.Result.Should().Be(MeatCarcassCreateResult.Disabled);
        disabled.Message.Should().NotBe(denied.Message);
    }

    [Fact]
    public async Task A_server_error_about_qty_shows_the_server_text()
    {
        Server(Throws(new ApiException("Поле qty обязательно для части", 400, Json("""{"parts":[{"qty":["required"]}]}"""))));

        var outcome = await MeatCarcassCreate.CreateAsync(Request(), "k");

        outcome.Result.Should().Be(MeatCarcassCreateResult.Failed);
        outcome.Message.Should().Be("Поле qty обязательно для части");
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(408)]
    public async Task A_server_failure_or_timeout_means_the_outcome_is_unknown(int status)
    {
        Server(Throws(new ApiException("сбой", status)));

        var outcome = await MeatCarcassCreate.CreateAsync(Request(), "k");

        outcome.Result.Should().Be(MeatCarcassCreateResult.NoAnswer);
        outcome.Message.Should().Contain("Повторить");
    }

    [Fact]
    public async Task A_network_break_means_the_outcome_is_unknown()
    {
        Server(Throws(new TaskCanceledException("таймаут")));

        (await MeatCarcassCreate.CreateAsync(Request(), "k")).Result.Should().Be(MeatCarcassCreateResult.NoAnswer);
    }

    [Theory]
    [InlineData("""{"role":"owner"}""", true)]
    [InlineData("""{"role":"admin"}""", true)]
    [InlineData("""{"role":"cashier","can_edit_purchase_documents":true}""", true)]
    [InlineData("""{"role":"cashier"}""", false)]
    public void Only_owner_admin_or_the_purchase_documents_editor_may_create(string profile, bool expected) =>
        MeatCarcassCreate.CanManage(Json(profile)).Should().Be(expected);

    [Fact]
    public void Error_texts_exist_in_all_five_languages()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            foreach (var language in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = language;
                new[] { MeatCarcassCreate.PartsExceedWeightText(), MeatCarcassCreate.DeniedText(), MeatCarcassCreate.NoAnswerText(), MeatCarcassCreate.FailedText(), MeatCarcassCreate.CreatedText("1") }
                    .Should().OnlyContain(t => !string.IsNullOrWhiteSpace(t), language.ToString());
            }
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }
    // ------------------------------------------------------------------ 2026-12-21 (проверка 2): ключ не теряется при отказе входа, пустая/чужая компания

    /// <summary>401 (вход устарел) — запрос не принят, но и отказом по существу это не считается: запись и ключ остаются, повтор уходит с тем же ключом.</summary>
    [Fact]
    public async Task After_a_401_the_retry_keeps_the_same_key()
    {
        Server(Throws(Refusal(401, """{"detail":"expired"}""")), () => Json("""{"number":"8"}"""));
        var request = Request();

        var first = await Attempt(request);
        first.Result.Should().Be(MeatCarcassCreateResult.NotAccepted);
        first.Message.Should().Contain("Вход устарел");
        MeatCarcassCreate.HasUnanswered(request).Should().BeTrue("запись осталась");
        await Attempt(request);

        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"], "после входа повтор шлёт тот же ключ — второй туши не будет");
        MeatCarcassCreate.HasUnanswered(request).Should().BeFalse("создана — запись снята");
    }

    /// <summary>403 без делового кода (шлюз, истёкший вход) — тоже «не принято», ключ остаётся; с кодом permission_denied — отказ по существу.</summary>
    [Fact]
    public async Task A_403_without_a_business_code_keeps_the_key_but_permission_denied_removes_it()
    {
        Server(Throws(Refusal(403, """{"detail":"forbidden"}""")), Throws(Refusal(403, """{"code":"permission_denied"}""")));
        var request = Request();

        (await Attempt(request)).Result.Should().Be(MeatCarcassCreateResult.NotAccepted);
        MeatCarcassCreate.HasUnanswered(request).Should().BeTrue();
        (await Attempt(request)).Result.Should().Be(MeatCarcassCreateResult.Denied);
        MeatCarcassCreate.HasUnanswered(request).Should().BeFalse("явный отказ по праву — запись снята");
    }

    /// <summary>2026-12-21 (приёмка 1.18.15, Н-1): отказ «нет права» / «модуль выключен» на первой отправке окончателен (ключ снят), но после попытки БЕЗ ОТВЕТА ключ остаётся — туша могла создаться.</summary>
    [Theory]
    [InlineData("permission_denied")]
    [InlineData("carcasses_disabled")]
    public async Task A_denial_after_an_unanswered_attempt_keeps_the_key_but_a_first_denial_removes_it(string code)
    {
        Server(Throws(Refusal(403, "{\"code\":\"" + code + "\"}")), Throws(new HttpRequestException("обрыв")), Throws(Refusal(403, "{\"code\":\"" + code + "\"}")));

        var first = Request();
        (await Attempt(first)).Result.Should().BeOneOf(MeatCarcassCreateResult.Denied, MeatCarcassCreateResult.Disabled);
        MeatCarcassCreate.HasUnanswered(first).Should().BeFalse("первая отправка отказана по существу — ключ забыт");

        var second = Request() with { WeightKg = 470m };
        (await Attempt(second)).Result.Should().Be(MeatCarcassCreateResult.NoAnswer);
        var key = MeatCarcassCreate.LastUnanswered()!.Value.Key;
        (await Attempt(second)).Result.Should().BeOneOf(MeatCarcassCreateResult.Denied, MeatCarcassCreateResult.Disabled);
        MeatCarcassCreate.HasUnanswered(second).Should().BeTrue("до отказа была попытка без ответа — туша могла создаться, ключ остаётся");
        MeatCarcassCreate.BeginAttempt(second).Should().Be(key);
    }

    /// <summary>Нет токена/api (вышли из аккаунта посреди попытки) — запрос не ушёл, ключ остаётся.</summary>
    [Fact]
    public async Task Without_a_token_the_key_stays_and_the_retry_reuses_it()
    {
        var saved = ServerCarcasses.ApiProvider;
        try
        {
            ServerCarcasses.ApiProvider = () => null; // входа нет
            var request = Request();
            var key = MeatCarcassCreate.BeginAttempt(request)!;
            var outcome = await MeatCarcassCreate.CreateAsync(request, key);
            MeatCarcassCreate.Settle(request, key, outcome);

            outcome.Result.Should().Be(MeatCarcassCreateResult.NotAccepted);
            outcome.Message.Should().Be(MeatCarcassActions.NoLinkText());
            MeatCarcassCreate.HasUnanswered(request).Should().BeTrue();
            MeatCarcassCreate.BeginAttempt(request).Should().Be(key, "повтор после входа — тот же ключ");
        }
        finally
        {
            ServerCarcasses.ApiProvider = saved;
        }
    }

    /// <summary>400/422 — отказ по существу: запись снимается, следующая попытка с новым ключом.</summary>
    [Theory]
    [InlineData(400)]
    [InlineData(422)]
    public async Task A_400_or_422_refusal_removes_the_entry(int status)
    {
        Server(Throws(Refusal(status, """{"weight":["bad"]}""")));
        var request = Request();

        (await Attempt(request)).Result.Should().Be(MeatCarcassCreateResult.Failed);

        MeatCarcassCreate.HasUnanswered(request).Should().BeFalse();
    }

    /// <summary>Другая прочая 4xx (404 шлюза) — не отказ по существу: ключ остаётся.</summary>
    [Fact]
    public async Task An_unknown_4xx_keeps_the_key()
    {
        Server(Throws(Refusal(404, """{"detail":"nf"}""")));
        var request = Request();

        (await Attempt(request)).Result.Should().Be(MeatCarcassCreateResult.NotAccepted);

        MeatCarcassCreate.HasUnanswered(request).Should().BeTrue();
    }

    /// <summary>Пустая компания в событии — ничего не делаем: ни стирания, ни усыновления.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task An_empty_company_event_changes_nothing(string? companyId)
    {
        Server(Throws(new HttpRequestException("обрыв")));
        await Attempt(Request());
        MeatCarcassCreate.CompanyIdProbe = () => null;
        var before = File.ReadAllText(_pendingFile);

        typeof(CompanyInfoService).GetMethod("RaiseCompanyChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [companyId]);

        File.ReadAllText(_pendingFile).Should().Be(before, "файл не тронут");
        MeatCarcassCreate.LastUnanswered().Should().NotBeNull();
    }

    /// <summary>Записи чужой компании ключ не отдают: ни LastUnanswered, ни AttemptKey, ни BeginAttempt, ни HasUnanswered; своя запись остаётся.</summary>
    [Fact]
    public async Task Entries_of_another_company_are_not_used()
    {
        Server(Throws(new HttpRequestException("обрыв")));
        var request = Request();
        await Attempt(request); // компания co-1
        var keyA = MeatCarcassCreate.LastUnanswered()!.Value.Key;

        MeatCarcassCreate.CompanyIdProbe = () => "co-2";
        MeatCarcassCreate.LastUnanswered().Should().BeNull();
        MeatCarcassCreate.HasUnanswered(request).Should().BeFalse();
        MeatCarcassCreate.AttemptKey(request).Should().NotBe(keyA);
        var keyB = MeatCarcassCreate.BeginAttempt(request)!;
        keyB.Should().NotBe(keyA, "чужой ключ не берём");

        MeatCarcassCreate.CompanyIdProbe = () => "co-1";
        MeatCarcassCreate.LastUnanswered()!.Value.Key.Should().Be(keyA, "запись своей компании сохранилась");
        MeatCarcassCreate.BeginAttempt(request).Should().Be(keyA);
    }
}
