using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М5): схема разделки туши — доли зон «мякоть / на кости / кости, жир, потери» по весу частей с сервера; «нет частей» — схемы нет; доли не превышают 100 %.</summary>
public sealed class MeatSchemeTests
{
    private static MeatCarcassFigures Carcass(decimal? weight, decimal? loss, params (string Name, decimal Kg)[] parts) =>
        new("c1", "Т-1", "Говядина", null, true, weight, null, null, null, null, null, loss, null, null, null,
            parts.Select(p => new MeatCarcassPart(p.Name, p.Kg, MeatZones.Classify(p.Name, null))).ToList());

    private static decimal Share(MeatScheme s, MeatZone zone) => s.Zones.Single(z => z.Zone == zone).Share;

    [Fact]
    public void Shares_AreByPartWeight_WithServerLossInTheLastZone()
    {
        var s = MeatSchemeBuilder.Build(Carcass(100m, 10m, ("Вырезка", 50m), ("Рёбра на кости", 30m), ("Жир-обрезь", 10m)));
        s.HasParts.Should().BeTrue();
        s.LossDerived.Should().BeFalse("потери прислал сервер");
        s.TotalKg.Should().Be(100m);
        Share(s, MeatZone.Pulp).Should().Be(0.5m);
        Share(s, MeatZone.OnBone).Should().Be(0.3m);
        Share(s, MeatZone.BonesFatLoss).Should().Be(0.2m, "жир 10 кг + потери сервера 10 кг");
        s.Zones.Sum(z => z.Share).Should().Be(1m);
    }

    [Fact]
    public void LossIsTheRemainder_WhenServerSentNone_AndMarkedAsDerived()
    {
        var s = MeatSchemeBuilder.Build(Carcass(100m, null, ("Вырезка", 60m), ("Рёбра на кости", 20m)));
        s.LossDerived.Should().BeTrue();
        Share(s, MeatZone.BonesFatLoss).Should().Be(0.2m, "100 − 60 − 20");
    }

    [Fact]
    public void NoParts_NoScheme_JustTheTotalWeight()
    {
        var s = MeatSchemeBuilder.Build(Carcass(250m, 6m));
        s.HasParts.Should().BeFalse("части ещё не внесены");
        s.Zones.Should().BeEmpty();
        s.TotalKg.Should().Be(250m);
        MeatSchemeBuilder.Build(Carcass(null, null)).TotalKg.Should().Be(0m);
    }

    [Fact]
    public void PartsWithoutWeight_AreNotParts()
    {
        var withoutKg = new MeatCarcassFigures("c1", "Т-1", "", null, true, 100m, null, null, null, null, null, null, null, null, null,
            [new MeatCarcassPart("Вырезка", 0m, MeatZone.Pulp)]);
        MeatSchemeBuilder.Build(withoutKg).HasParts.Should().BeFalse();
    }

    [Fact]
    public void PartsHeavierThanTheCarcass_AreNormalized_SharesNeverExceedOne()
    {
        var s = MeatSchemeBuilder.Build(Carcass(100m, 0m, ("Вырезка", 90m), ("Рёбра на кости", 60m)));
        s.Zones.Sum(z => z.Share).Should().BeLessThanOrEqualTo(1m);
        Share(s, MeatZone.Pulp).Should().Be(0.6m);
        Share(s, MeatZone.OnBone).Should().Be(0.4m);
    }

    [Fact]
    public void UnknownWeightOfCarcass_UsesTheSumOfParts()
    {
        var s = MeatSchemeBuilder.Build(Carcass(null, null, ("Вырезка", 3m), ("Жир", 1m)));
        s.TotalKg.Should().Be(4m);
        Share(s, MeatZone.Pulp).Should().Be(0.75m);
        Share(s, MeatZone.BonesFatLoss).Should().Be(0.25m);
        s.LossDerived.Should().BeFalse("веса туши нет — остаток не из чего считать");
    }

    [Theory]
    [InlineData("Мякоть бедра", MeatZone.Pulp)]
    [InlineData("Мякоть без костей", MeatZone.Pulp)]
    [InlineData("Говядина на кости", MeatZone.OnBone)]
    [InlineData("Рёбра", MeatZone.OnBone)]
    [InlineData("Голяшка", MeatZone.OnBone)]
    [InlineData("Кости суповые", MeatZone.BonesFatLoss)]
    [InlineData("Жир", MeatZone.BonesFatLoss)]
    [InlineData("Обрезь", MeatZone.BonesFatLoss)]
    [InlineData("Рибай", MeatZone.Pulp)]
    [InlineData("Вырезка", MeatZone.Pulp)]
    [InlineData("Boneless thigh", MeatZone.Pulp)]
    [InlineData("Beef bones", MeatZone.BonesFatLoss)]
    // 2026-12-20: «без жира» / «нежирная» — мякоть (раньше слово «жир» уводило их в «кости, жир, потери»); «жир» — только отдельное слово
    [InlineData("Мякоть без жира", MeatZone.Pulp)]
    [InlineData("Говядина нежирная", MeatZone.Pulp)]
    [InlineData("Вырезка обезжиренная", MeatZone.Pulp)]
    [InlineData("Lean beef, fat-free", MeatZone.Pulp)]
    [InlineData("Нутряной жир", MeatZone.BonesFatLoss)]
    [InlineData("Жира внутренние", MeatZone.BonesFatLoss)]
    [InlineData("Баранина на кости без жира", MeatZone.OnBone)]
    [InlineData("Мякоть бёдер с жиром", MeatZone.BonesFatLoss)]
    [InlineData("Мякоть, не жирная", MeatZone.Pulp)]
    public void PartNames_AreMappedToZones(string name, MeatZone expected) => MeatZones.Classify(name, null).Should().Be(expected);

    [Fact]
    public void ServerHint_BeatsTheName()
    {
        MeatZones.Classify("Вырезка", "bone_in").Should().Be(MeatZone.OnBone);
        MeatZones.Classify("Вырезка", "fat").Should().Be(MeatZone.BonesFatLoss);
        MeatZones.Classify("Рёбра", "pulp").Should().Be(MeatZone.Pulp);
    }

    [Fact]
    public void VisualFractions_SumToOne_AndTinyZonesStayVisible()
    {
        var f = MeatSchemeBuilder.VisualFractions([0.98m, 0.015m, 0.005m]);
        f.Sum().Should().BeApproximately(1.0, 1e-9);
        f.Min().Should().BeGreaterThan(0.05, "узкая зона остаётся видимой");
        MeatSchemeBuilder.VisualFractions([]).Should().BeEmpty();
        MeatSchemeBuilder.VisualFractions([1m]).Should().Equal(1.0);
    }
}
