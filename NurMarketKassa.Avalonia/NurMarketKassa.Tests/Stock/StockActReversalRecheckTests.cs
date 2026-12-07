using FluentAssertions;
using NurMarketKassa.Services;
using static NurMarketKassa.Services.StockActReversal;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-07 (аудит 07.12, дыра №5): документ отмены акта ставит АБСОЛЮТНЫЙ остаток (прочитанный − разница акта). Чтобы продажа на другой кассе между чтением остатка и «провести» не затёрлась,
/// касса перечитывает остатки части перед созданием документа и сверяет их (Recheck): не изменился — строка как была; изменился — цель пересчитывается; ушла бы в минус — отказ с текстом;
/// остаток уже равен цели — строка не нужна. Остаточное окно (доли секунды между последним чтением и проведением на сервере) описано в коде. Запускать только tools/qa/test-safe.ps1.</summary>
public sealed class StockActReversalRecheckTests
{
    // акт добавил 10 штук: остаток был 5, стал 15; отмена должна вернуть 5 (цель = текущий − 10)
    private static PlanLine Line(double current = 15, double delta = 10) => new("p1", "Товар", current, delta, Math.Round(current - delta, 3));

    private static Dictionary<string, double> Fresh(double now) => new() { ["p1"] = now };

    [Fact]
    public void StockUnchanged_LineStaysAsPlanned()
    {
        var (lines, changed) = Recheck([Line()], Fresh(15));

        changed.Should().BeEmpty();
        lines.Should().ContainSingle().Which.Should().Be(Line());
    }

    [Fact]
    public void StockChangedBySale_TargetIsRecalculatedFromFreshStock_NotOverwritten()
    {
        // между чтением и проведением продали 3 штуки: было 15, стало 12 → цель 12 − 10 = 2, а не 5 (5 «вернуло» бы проданное)
        var (lines, changed) = Recheck([Line()], Fresh(12));

        changed.Should().BeEmpty();
        var line = lines.Should().ContainSingle().Subject;
        line.Current.Should().Be(12);
        line.Target.Should().Be(2);
        line.Delta.Should().Be(10);
    }

    [Fact]
    public void StockFellSoFarThatCancellationWouldGoNegative_IsRefusedWithText()
    {
        // продали 8 из 15: осталось 7, а отмена вычла бы 10 → −3
        var (lines, changed) = Recheck([Line()], Fresh(7));

        lines.Should().BeEmpty();
        var text = changed.Should().ContainSingle().Subject;
        text.Should().Contain("Товар").And.Contain("-3", "в тексте — товар и то, каким стал бы остаток");
    }

    [Fact]
    public void FreshStockAlreadyEqualsNewTarget_LineIsDropped()
    {
        // разница 0 (в нормальном плане таких строк нет): цель равна свежему остатку — писать нечего
        var (lines, changed) = Recheck([new PlanLine("p1", "Товар", 5, 0, 5)], Fresh(7));

        changed.Should().BeEmpty();
        lines.Should().BeEmpty();
    }

    [Fact]
    public void ProductMissingFromFreshRead_KeepsPlannedLine()
    {
        var (lines, changed) = Recheck([Line()], new Dictionary<string, double>());

        changed.Should().BeEmpty();
        lines.Should().ContainSingle();
    }

    [Fact]
    public void OnlyChangedLinesAreRecalculated_OthersKeepTheirTargets()
    {
        var other = new PlanLine("p2", "Другой", 20, 4, 16);
        var (lines, changed) = Recheck([Line(), other], new Dictionary<string, double> { ["p1"] = 12, ["p2"] = 20 });

        changed.Should().BeEmpty();
        lines.Single(l => l.ProductId == "p1").Target.Should().Be(2);
        lines.Single(l => l.ProductId == "p2").Should().Be(other);
    }
}
