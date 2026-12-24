using FluentAssertions;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-21 (страховка от петли отказов при оплате): когда повторное окно оплаты берёт итог сервера, а когда — прежний расчёт кассы.</summary>
public sealed class ServerTotalHintTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static ServerTotalHint Hint(double server = 5403.04, double calc = 5402.94, string? session = "s1", int minutesAgo = 1) =>
        new(session, server, calc, Now.AddMinutes(-minutesAgo));

    [Fact]
    public void Same_receipt_after_a_mismatch_takes_the_server_total()
    {
        Hint().ForDialog("s1", 5402.94, Now).Should().Be(5403.04);
    }

    [Fact]
    public void Server_total_lower_than_the_till_total_is_taken_too()
    {
        Hint(server: 95, calc: 100).ForDialog("s1", 100, Now).Should().Be(95);
    }

    [Fact]
    public void Another_receipt_tab_does_not_get_it()
    {
        Hint().ForDialog("s2", 5402.94, Now).Should().BeNull();
    }

    [Fact]
    public void A_changed_receipt_does_not_get_it()
    {
        Hint().ForDialog("s1", 5500, Now).Should().BeNull("кассир поменял чек — итог сервера устарел");
    }

    [Fact]
    public void An_old_hint_is_not_used()
    {
        Hint(minutesAgo: 11).ForDialog("s1", 5402.94, Now).Should().BeNull();
        Hint(minutesAgo: 9).ForDialog("s1", 5402.94, Now).Should().Be(5403.04);
    }

    [Fact]
    public void When_the_totals_already_agree_there_is_nothing_to_override()
    {
        Hint(server: 5402.94, calc: 5402.94).ForDialog("s1", 5402.94, Now).Should().BeNull("без расхождения поведение прежнее");
    }

    [Fact]
    public void A_broken_server_total_is_ignored()
    {
        Hint(server: double.NaN).ForDialog("s1", 5402.94, Now).Should().BeNull();
        Hint(server: -1).ForDialog("s1", 5402.94, Now).Should().BeNull();
        Hint(server: 0).ForDialog("s1", 5402.94, Now).Should().BeNull("2026-12-21 (Н-3): итог сервера 0 — не подсказка");
    }

    /// <summary>2026-12-21 (ревью денег Н-4): товар заменили на другой той же цены — итог тот же, а отпечаток чека другой: подсказка не применяется.</summary>
    [Fact]
    public void A_receipt_with_the_same_total_but_other_lines_does_not_get_it()
    {
        var before = Cart(("p-1", 2, 50));
        var hint = new ServerTotalHint("s1", 95, 100, Now.AddMinutes(-1), ServerTotalHint.CartFingerprint(before));

        hint.ForDialog("s1", 100, Now, ServerTotalHint.CartFingerprint(Cart(("p-1", 2, 50)))).Should().Be(95, "чек тот же");
        hint.ForDialog("s1", 100, Now, ServerTotalHint.CartFingerprint(Cart(("p-2", 2, 50)))).Should().BeNull("другой товар той же цены");
        hint.ForDialog("s1", 100, Now, ServerTotalHint.CartFingerprint(Cart(("p-1", 1, 100)))).Should().BeNull("количество и цена другие, итог тот же");
    }

    private static System.Text.Json.JsonElement Cart(params (string Pid, double Qty, double Price)[] lines)
    {
        var items = string.Join(",", lines.Select(l => "{\"product_id\":\"" + l.Pid + "\",\"quantity\":" + l.Qty.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + ",\"unit_price\":" + l.Price.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}"));
        return System.Text.Json.JsonDocument.Parse("{\"items\":[" + items + "]}").RootElement.Clone();
    }
}
