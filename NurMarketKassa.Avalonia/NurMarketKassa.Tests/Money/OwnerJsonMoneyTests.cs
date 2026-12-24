using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Money;

// 2026-12-19 (аудит программы владельца, п. 1): деньги «Сводки» — decimal. Раньше сумма сервера + продажи касс по сети
// считалась в double: 0,1+0,2 давало 0,30000000000000004, а большие суммы теряли копейки.
public class OwnerJsonMoneyTests
{
    private static JsonElement Obj(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Num_ReadsNumberAndString_AsExactDecimal()
    {
        var o = Obj("""{"a":0.1,"b":"0.2","c":123456789012.34,"d":null}""");
        OwnerJsonMoney.Num(o, "a").Should().Be(0.1m);
        OwnerJsonMoney.Num(o, "b").Should().Be(0.2m);
        OwnerJsonMoney.Num(o, "c").Should().Be(123456789012.34m);
        OwnerJsonMoney.Num(o, "d").Should().Be(0m);
        OwnerJsonMoney.Num(o, "missing").Should().Be(0m);
    }

    [Fact]
    public void Num_ExponentAndHugeNumbers_DoNotThrow()
    {
        var o = Obj("""{"e":1.5e3,"h":1e300}""");
        OwnerJsonMoney.Num(o, "e").Should().Be(1500m);
        OwnerJsonMoney.Num(o, "h").Should().Be(0m);
    }

    [Fact]
    public void ServerSum_PlusLanSales_HasNoRoundingError()
    {
        // сумма сервера 0,1; три продажи касс по 0,1 / 0,2 / 0,3 → ровно 0,7 (в double — 0,7000000000000001 и т. п.)
        var cards = new JsonObject { ["revenue"] = 0.1m };
        double[] lan = { 0.1, 0.2, 0.3 };
        var revenue = OwnerJsonMoney.NodeNum(cards["revenue"]) + lan.Sum(OwnerJsonMoney.FromDouble);
        revenue.Should().Be(0.7m);
        cards["revenue"] = revenue;
        OwnerJsonMoney.NodeNum(cards["revenue"]).Should().Be(0.7m);
    }

    [Fact]
    public void ManySmallSales_SumExactly()
    {
        var total = 0m;
        for (var i = 0; i < 10; i++)
            total += OwnerJsonMoney.FromDouble(0.1);
        total.Should().Be(1.0m);
        // в double тот же ряд даёт 0,9999999999999999
        var plain = 0.0;
        for (var i = 0; i < 10; i++)
            plain += 0.1;
        plain.Should().NotBe(1.0, "контроль: double действительно копит ошибку, ради этого перешли на decimal");
    }

    [Fact]
    public void BigSums_KeepKopecks()
    {
        var node = JsonNode.Parse("""{"revenue":9007199254740993.25}""")!;
        // 2^53 + 1: в double копейки и единица теряются
        OwnerJsonMoney.NodeNum(node["revenue"]).Should().Be(9007199254740993.25m);

        var o = Obj("""{"revenue":123456789012345.67}""");
        (OwnerJsonMoney.Num(o, "revenue") + OwnerJsonMoney.FromDouble(0.01)).Should().Be(123456789012345.68m);
    }

    [Fact]
    public void FromDouble_RemovesBinaryTail_AndSurvivesNaNAndHuge()
    {
        OwnerJsonMoney.FromDouble(0.1 + 0.2).Should().Be(0.3m);
        OwnerJsonMoney.FromDouble(double.NaN).Should().Be(0m);
        OwnerJsonMoney.FromDouble(double.PositiveInfinity).Should().Be(0m);
        OwnerJsonMoney.FromDouble(1e30).Should().Be(0m);
    }

    [Fact]
    public void NodeNum_ReadsDoubleStringAndNull()
    {
        OwnerJsonMoney.NodeNum(JsonValue.Create(2.5)).Should().Be(2.5m);
        OwnerJsonMoney.NodeNum(JsonValue.Create("7.25")).Should().Be(7.25m);
        OwnerJsonMoney.NodeNum(null).Should().Be(0m);
    }

    // 2026-12-20: столбец «сегодня» на графике «Сводки» дорисовывается из итога карточки — только когда итог точно есть.
    [Fact]
    public void TodayRevenueFromCards_OnlyForSingleTodayPeriodWithPositiveRevenue()
    {
        var today = new DateTime(2026, 12, 20);
        var report = Obj("""{"cards":{"revenue":12500.5}}""");
        OwnerJsonMoney.TodayRevenueFromCards(report, today, today, today).Should().Be(12500.5m);
        OwnerJsonMoney.TodayRevenueFromCards(report, today.AddDays(-6), today, today).Should().BeNull("период — неделя: итог карточки не равен сегодняшнему дню");
        OwnerJsonMoney.TodayRevenueFromCards(report, today.AddDays(-1), today.AddDays(-1), today).Should().BeNull("вчера — не сегодня");
        OwnerJsonMoney.TodayRevenueFromCards(Obj("""{"cards":{"revenue":0}}"""), today, today, today).Should().BeNull("нулевая выручка — нечего рисовать");
        OwnerJsonMoney.TodayRevenueFromCards(Obj("""{"cards":{"transactions":3}}"""), today, today, today).Should().BeNull("поля выручки нет — не выдумываем");
        OwnerJsonMoney.TodayRevenueFromCards(Obj("""{}"""), today, today, today).Should().BeNull();
    }

    [Fact]
    public void FillTodayBar_AddsMissingOrZeroToday_ButKeepsServerValue()
    {
        var today = new DateTime(2026, 12, 20);
        var missing = new Dictionary<DateTime, decimal> { [today.AddDays(-1)] = 300m };
        OwnerJsonMoney.FillTodayBar(missing, 900m, today);
        missing[today].Should().Be(900m);

        var zero = new Dictionary<DateTime, decimal> { [today] = 0m };
        OwnerJsonMoney.FillTodayBar(zero, 900m, today);
        zero[today].Should().Be(900m);

        var own = new Dictionary<DateTime, decimal> { [today] = 450m };
        OwnerJsonMoney.FillTodayBar(own, 900m, today);
        own[today].Should().Be(450m, "своё значение сервера не заменяем");

        var none = new Dictionary<DateTime, decimal>();
        OwnerJsonMoney.FillTodayBar(none, null, today);
        none.Should().BeEmpty("итога нет — столбец не рисуем");
    }
}
