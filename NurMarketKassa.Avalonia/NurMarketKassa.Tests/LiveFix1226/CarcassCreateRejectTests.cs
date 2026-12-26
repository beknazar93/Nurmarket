using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.LiveFix1226;

/// <summary>2026-12-26 (живая проверка «Новая туша»: HTTP 400, человек видел только «Проверьте данные туши.», в журнале — «Failed (HTTP 400)»):
/// поля, отклонённые сервером, — понятным текстом с названием поля формы, а код и поля — в журнал.</summary>
public sealed class CarcassCreateRejectTests
{
    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

    [Fact]
    public void Drf_root_fields_become_readable_text()
    {
        var ex = new ApiException("Проверьте данные туши.", 400, Json("""{"detail":"Проверьте данные туши.","first_due_date":["Обязательное поле."],"parts":[{"product":["Товар не весовой."]},{}]}"""));
        var outcome = MeatCarcassCreate.Classify(ex);
        outcome.Result.Should().Be(MeatCarcassCreateResult.Failed);
        outcome.Message.Should().StartWith("Сервер не создал тушу: ")
            .And.Contain("Срок оплаты долга — Обязательное поле.")
            .And.Contain("Части туши — Товар не весовой.");
        MeatCarcassCreate.RejectLogTail(ex).Should().Contain("first_due_date: Обязательное поле.").And.Contain("parts.product: Товар не весовой.");
    }

    [Fact]
    public void Fields_object_and_code_are_read_and_logged()
    {
        var ex = new ApiException("Проверьте данные туши.", 400, Json("""{"code":"validation_error","detail":"Проверьте данные туши.","fields":{"payment_type":"Неизвестный способ оплаты."}}"""));
        MeatCarcassCreate.Classify(ex).Message.Should().Be("Сервер не создал тушу: Оплата поставщику — Неизвестный способ оплаты.");
        MeatCarcassCreate.RejectLogTail(ex).Should().Contain("код validation_error").And.Contain("payment_type");
    }

    [Fact]
    public void Without_fields_the_server_detail_stays_and_is_logged()
    {
        var ex = new ApiException("Проверьте данные туши.", 400, Json("""{"detail":"Проверьте данные туши."}"""));
        MeatCarcassCreate.Classify(ex).Message.Should().Be("Проверьте данные туши.");
        MeatCarcassCreate.RejectLogTail(ex).Should().Contain("detail: Проверьте данные туши.");
    }

    [Fact]
    public void Indexed_part_fields_name_the_part_by_its_row_number()
    {
        // 2026-12-26 (живая проверка): сервер прислал «parts[0].product» и «parts[1].qty» — в окне было сырое «parts[0].product»
        var ex = new ApiException("Проверьте данные туши.", 400, Json("""{"detail":"Проверьте данные туши.","code":"validation_error","fields":{"parts[0].product":["Нужен весовой товар (кг)."],"parts[1].qty":["Обязательно."]}}"""));
        MeatCarcassCreate.Classify(ex).Message.Should().Be("Сервер не создал тушу: Часть туши №1 — Нужен весовой товар (кг).; Вес части туши №2 — Обязательно.");
        MeatCarcassCreate.FieldLabel("parts.2.qty").Should().Be("Вес части туши №3");
    }
}
