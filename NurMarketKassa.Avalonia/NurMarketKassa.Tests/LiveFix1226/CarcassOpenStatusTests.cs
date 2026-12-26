using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.LiveFix1226;

/// <summary>2026-12-26 (живая проверка «Мясного отдела»): «Туш за этот период нет», хотя тестовые туши от 17.12 открыты. Явный статус сервера «open» главнее остатка 0
/// (туша разделана на куски, но не закрыта) — такая туша попадает в блок «Туши» как открытая; блок знает, сколько туш всего прислал сервер (для честной надписи).</summary>
public sealed class CarcassOpenStatusTests
{
    private static IReadOnlyList<MeatCarcassFigures> Parse(string json) => MeatCarcassParser.Parse(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void ExplicitOpenStatus_WithZeroLeft_IsStillOpen_AndShownInPeriodBlock()
    {
        var list = Parse("""[{"id":"c1","number":"Т-1","status":"open","arrived_at":"2026-12-17T10:00:00Z","left":0},{"id":"c2","number":"Т-2","status":"sold","arrived_at":"2026-12-10T10:00:00Z","left":0},{"id":"c3","number":"Т-3","arrived_at":"2026-12-11T10:00:00Z","left":0}]""");
        list.Single(c => c.Id == "c1").IsOpen.Should().BeTrue("сервер сказал «open» — туша открыта, пока её не закрыли");
        list.Single(c => c.Id == "c2").IsOpen.Should().BeFalse();
        list.Single(c => c.Id == "c3").IsOpen.Should().BeFalse("статуса нет, остаток 0 — как раньше: продавать нечего");
        var block = MeatReportBuilder.BuildCarcasses(list, new DateTime(2026, 12, 20), new DateTime(2026, 12, 26), canSeePurchase: true)!;
        block.Rows.Select(r => r.Id).Should().Equal("c1");
        block.TotalOnServer.Should().Be(3);
    }
}
