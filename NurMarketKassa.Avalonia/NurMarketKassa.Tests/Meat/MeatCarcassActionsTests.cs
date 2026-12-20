using System.Net.Http;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-20 (ответ Умара 19.12, «Мясной отдел»): закрытие и удаление туши. Сервер подставной (<see cref="MeatCarcassActions.SendOverride"/>), боевого нет.
/// Права (владелец, админ, can_edit_purchase_documents), запрос закрытия ({write_off_rest} + Idempotency-Key), 403 → «нет права», 409 carcass_not_empty (left_kg, parts[]) и повтор с write_off_rest:true,
/// 409 stock_mismatch → «сначала ревизия», 409 carcass_in_use, 404, нет связи (исход неизвестен), удаление (DELETE).</summary>
[Collection("UserPreferences")] // 2026-12-20: меняет язык — по правилу SharedStateIsolationTests только в коллекции без параллельности
public sealed class MeatCarcassActionsTests : IDisposable
{
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;
    private readonly List<(HttpMethod Method, string Path, string Body, IReadOnlyDictionary<string, string>? Headers)> _calls = [];

    public MeatCarcassActionsTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        MeatCarcassActions.SendOverride = null;
        MeatCarcassActions.PendingCloseKeys.Clear();
    }

    public void Dispose()
    {
        MeatCarcassActions.SendOverride = null;
        MeatCarcassActions.PendingCloseKeys.Clear();
        UserPreferences.Instance.Language = _savedLanguage;
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static ApiException Refusal(int status, string body) => new("сервер отказал", status, Json(body));

    /// <summary>Подставной сервер: записывает запросы, на каждый ответ берёт следующее действие из очереди (исключение — отказ).</summary>
    private void Server(params Func<JsonElement>[] answers)
    {
        var queue = new Queue<Func<JsonElement>>(answers);
        MeatCarcassActions.SendOverride = (method, path, body, headers, _) =>
        {
            _calls.Add((method, path, body is null ? "" : JsonSerializer.Serialize(body), headers));
            return Task.FromResult(queue.Count > 0 ? queue.Dequeue()() : Json("{}"));
        };
    }

    private static Func<JsonElement> Throws(ApiException ex) => () => throw ex;

    // ------------------------------------------------------------------ права

    [Theory]
    [InlineData("""{"role":"owner"}""", true)]
    [InlineData("""{"role":"admin"}""", true)]
    [InlineData("""{"role":"cashier","can_edit_purchase_documents":true}""", true)]
    [InlineData("""{"role":"manager","can_edit_purchase_documents":true}""", true)]
    [InlineData("""{"role":"cashier"}""", false)]
    [InlineData("""{"role":"manager","can_edit_purchase_documents":false}""", false)]
    [InlineData("""{"role":"cashier","can_view_sale":true}""", false)]
    public void Only_owner_admin_or_the_purchase_documents_editor_may_manage_carcasses(string profile, bool expected) =>
        MeatCarcassActions.CanManage(Json(profile)).Should().Be(expected);

    // ------------------------------------------------------------------ закрытие

    [Fact]
    public async Task Close_posts_write_off_rest_false_with_an_idempotency_key()
    {
        Server(() => Json("{}"));

        var outcome = await MeatCarcassActions.CloseAsync("c-1", writeOffRest: false);

        outcome.Ok.Should().BeTrue();
        _calls.Should().ContainSingle();
        _calls[0].Method.Should().Be(HttpMethod.Post);
        _calls[0].Path.Should().Be("api/main/carcasses/c-1/close/");
        Json(_calls[0].Body).GetProperty("write_off_rest").GetBoolean().Should().BeFalse();
        _calls[0].Headers.Should().ContainKey("Idempotency-Key");
        Guid.TryParse(_calls[0].Headers!["Idempotency-Key"], out _).Should().BeTrue();
    }

    [Fact]
    public async Task Forbidden_close_says_there_is_no_right_to_close_carcasses()
    {
        Server(Throws(Refusal(403, """{"code":"permission_denied","detail":"Нет права"}""")));

        var outcome = await MeatCarcassActions.CloseAsync("c-1", false);

        outcome.Result.Should().Be(MeatCarcassResult.Denied);
        outcome.Message.Should().StartWith("Нет права закрывать туши");
    }

    [Fact]
    public async Task Forbidden_delete_says_there_is_no_right_to_delete_carcasses()
    {
        Server(Throws(Refusal(403, """{"code":"permission_denied"}""")));

        var outcome = await MeatCarcassActions.DeleteAsync("c-1");

        outcome.Result.Should().Be(MeatCarcassResult.Denied);
        outcome.Message.Should().StartWith("Нет права удалять туши");
    }

    [Fact]
    public async Task Not_empty_carcass_returns_left_kg_and_parts_and_then_closes_with_write_off_rest_true()
    {
        Server(
            Throws(Refusal(409, """{"code":"carcass_not_empty","left_kg":"12.5","parts":[{"product":{"id":"p1","name":"Лопатка"},"left_kg":7.5},{"name":"Рёбра","qty":"5"}]}""")),
            () => Json("{}"));

        var first = await MeatCarcassActions.CloseAsync("c-1", writeOffRest: false);

        first.Result.Should().Be(MeatCarcassResult.NotEmpty);
        first.LeftKg.Should().Be(12.5m);
        first.Parts.Should().HaveCount(2);
        first.Parts![0].Should().Be(new MeatCarcassLeftPart("Лопатка", 7.5m));
        first.Parts[1].Should().Be(new MeatCarcassLeftPart("Рёбра", 5m));
        first.Message.Should().Contain("Осталось 12,5 кг").And.Contain("Лопатка — 7,5 кг").And.Contain("Рёбра — 5 кг").And.Contain("Списать остаток и закрыть");
        _calls.Should().ContainSingle("пока человек не согласился, остаток не списывается");

        var second = await MeatCarcassActions.CloseAsync("c-1", writeOffRest: true);

        second.Ok.Should().BeTrue();
        _calls.Should().HaveCount(2);
        Json(_calls[1].Body).GetProperty("write_off_rest").GetBoolean().Should().BeTrue("повтор после согласия — с write_off_rest:true");
        _calls[1].Headers!["Idempotency-Key"].Should().NotBe(_calls[0].Headers!["Idempotency-Key"], "другое тело — другое намерение, другой ключ");
    }

    [Fact]
    public async Task Not_empty_without_parts_or_weight_still_asks_about_the_rest()
    {
        Server(Throws(Refusal(409, """{"code":"carcass_not_empty"}""")));

        var outcome = await MeatCarcassActions.CloseAsync("c-1", false);

        outcome.Result.Should().Be(MeatCarcassResult.NotEmpty);
        outcome.LeftKg.Should().BeNull();
        outcome.Parts.Should().BeEmpty();
        outcome.Message.Should().Contain("Мясо ещё осталось");
    }

    [Fact]
    public async Task Stock_mismatch_asks_for_a_stock_count_first()
    {
        Server(Throws(Refusal(409, """{"code":"stock_mismatch"}""")));

        var outcome = await MeatCarcassActions.CloseAsync("c-1", writeOffRest: true);

        outcome.Result.Should().Be(MeatCarcassResult.StockMismatch);
        outcome.Message.Should().Be("Остаток на складе меньше, чем в туше — сначала проведите ревизию.");
    }

    [Fact]
    public async Task Delete_uses_the_DELETE_method_and_a_carcass_in_use_says_only_close()
    {
        Server(Throws(Refusal(409, """{"code":"carcass_in_use"}""")));

        var outcome = await MeatCarcassActions.DeleteAsync("c 2");

        _calls[0].Method.Should().Be(HttpMethod.Delete);
        _calls[0].Path.Should().Be("api/main/carcasses/c%202/");
        outcome.Result.Should().Be(MeatCarcassResult.InUse);
        outcome.Message.Should().Contain("только закрыть");
    }

    [Fact]
    public async Task Delete_succeeds()
    {
        Server(() => Json("{}"));

        (await MeatCarcassActions.DeleteAsync("c-1")).Ok.Should().BeTrue();
    }

    [Fact]
    public async Task A_carcass_that_is_already_gone_is_reported_so_the_list_gets_refreshed()
    {
        Server(Throws(Refusal(404, """{"code":"carcass_not_found"}""")));

        (await MeatCarcassActions.CloseAsync("c-1", false)).Result.Should().Be(MeatCarcassResult.NotFound);
    }

    [Fact]
    public async Task No_connection_means_the_outcome_is_unknown()
    {
        MeatCarcassActions.SendOverride = (_, _, _, _, _) => throw new HttpRequestException("нет сети");

        var outcome = await MeatCarcassActions.CloseAsync("c-1", false);

        outcome.Result.Should().Be(MeatCarcassResult.NoAnswer);
        outcome.Message.Should().Contain("Проверьте связь");
    }

    [Fact]
    public async Task A_retry_after_a_lost_answer_reuses_the_same_idempotency_key_so_the_rest_is_not_written_off_twice()
    {
        // 2026-12-20 (проверка Codex): ответ потерялся — сервер мог уже списать остаток; повтор обязан идти с тем же ключом
        Server(() => Json("{}"), () => Json("{}"));
        MeatCarcassActions.SendOverride = WrapNetworkFailureFirst(MeatCarcassActions.SendOverride!);

        (await MeatCarcassActions.CloseAsync("c-7", writeOffRest: true)).Result.Should().Be(MeatCarcassResult.NoAnswer);
        (await MeatCarcassActions.CloseAsync("c-7", writeOffRest: true)).Ok.Should().BeTrue();
        await MeatCarcassActions.CloseAsync("c-7", writeOffRest: true);

        _calls.Should().HaveCount(3);
        _calls[1].Headers!["Idempotency-Key"].Should().Be(_calls[0].Headers!["Idempotency-Key"], "повтор того же закрытия после потерянного ответа");
        _calls[2].Headers!["Idempotency-Key"].Should().NotBe(_calls[1].Headers!["Idempotency-Key"], "после ответа сервера ключ забыт");
    }

    /// <summary>Первый вызов записывается и падает сбоем сети (исход неизвестен), остальные идут в подставной сервер как есть.</summary>
    private Func<HttpMethod, string, object?, IReadOnlyDictionary<string, string>?, CancellationToken, Task<JsonElement>> WrapNetworkFailureFirst(
        Func<HttpMethod, string, object?, IReadOnlyDictionary<string, string>?, CancellationToken, Task<JsonElement>> inner)
    {
        var first = true;
        return (m, path, body, headers, ct) =>
        {
            if (!first)
                return inner(m, path, body, headers, ct);
            first = false;
            _calls.Add((m, path, body is null ? "" : JsonSerializer.Serialize(body), headers));
            throw new HttpRequestException("нет сети");
        };
    }

    [Fact]
    public async Task Any_other_server_error_keeps_the_server_text()
    {
        Server(Throws(Refusal(500, """{"detail":"что-то сломалось"}""")));

        var outcome = await MeatCarcassActions.CloseAsync("c-1", false);

        outcome.Result.Should().Be(MeatCarcassResult.Failed);
        outcome.Message.Should().Be("сервер отказал");
    }

    [Fact]
    public void Carcass_codes_have_friendly_texts_in_the_shared_error_parser()
    {
        ApiErrorParser.Friendly("stock_mismatch").Should().Be(MeatCarcassActions.StockMismatchText());
        ApiErrorParser.Friendly("carcass_in_use").Should().Be(MeatCarcassActions.InUseText());
    }

    [Fact]
    public void Texts_exist_in_all_five_languages_and_differ()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            var seen = new HashSet<string>();
            foreach (var language in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = language;
                var texts = new[]
                {
                    MeatCarcassActions.DeniedText(true), MeatCarcassActions.DeniedText(false), MeatCarcassActions.StockMismatchText(), MeatCarcassActions.InUseText(),
                    MeatCarcassActions.NotFoundText(), MeatCarcassActions.NoAnswerText(), MeatCarcassActions.NoLinkText(),
                    MeatCarcassActions.NotEmptyText(3m, [new MeatCarcassLeftPart("A", 1m)]),
                };
                texts.Should().OnlyContain(t => !string.IsNullOrWhiteSpace(t));
                seen.Add(texts[0]).Should().BeTrue("перевод «" + language + "» отличается от остальных");
            }
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }
}
