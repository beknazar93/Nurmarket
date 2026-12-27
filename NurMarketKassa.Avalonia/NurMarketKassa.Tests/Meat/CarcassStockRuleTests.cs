using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-28 (аудит денег/остатков, п. 1): одно правило туш для добавления в чек и для проверки перед оплатой — вес всех частей открытых туш в чеке ≤ остатка туш.</summary>
[Collection("ServerFeatures")]
public sealed class CarcassStockRuleTests : IDisposable
{
    private const string PartA = "csr-part-a", PartB = "csr-part-b", PartC = "csr-part-c", Other = "csr-other";

    public CarcassStockRuleTests()
    {
        ServerCarcasses.ResetForTests();
        ServerCarcasses.ModuleOverrideForTests = true;
    }

    public void Dispose() => ServerCarcasses.ResetForTests();

    private static ServerCarcass Carcass(string id, decimal? kg, bool open, params string[] parts) => new(id, id, DateTime.Today, kg, parts, open);

    [Fact]
    public void NoOpenCarcass_NotCovered_CardStockDecides()
    {
        ServerCarcasses.SetForTests([Carcass("c1", 10m, false, PartA)]);
        CarcassStockRule.IsCarcassPart(PartA).Should().BeFalse();
        CarcassStockRule.Covers(PartA, 1, []).Should().BeFalse("закрытая туша не в счёт — решает остаток карточки");
    }

    [Fact]
    public void ZeroCardStock_OpenCarcass10kg_Part1_5kg_Covered()
    {
        ServerCarcasses.SetForTests([Carcass("c1", 10m, true, PartA, PartB)]);
        CarcassStockRule.Covers(PartA, 1.5, []).Should().BeTrue();
        CarcassStockRule.Covers(PartA, 0, [(PartA, 1.5)]).Should().BeTrue("перед оплатой то же правило — строка уже в чеке");
    }

    [Fact]
    public void AllPartsOfOneCarcassInCart_ShareItsWeight()
    {
        ServerCarcasses.SetForTests([Carcass("c1", 10m, true, PartA, PartB)]);
        CarcassStockRule.Covers(PartA, 0, [(PartA, 6), (PartB, 4)]).Should().BeTrue("ровно 10 кг");
        CarcassStockRule.Covers(PartA, 0, [(PartA, 6), (PartB, 4.1)]).Should().BeFalse("часть Б той же туши тоже в счёт");
        CarcassStockRule.Covers(PartB, 0.1, [(PartA, 6), (PartB, 4)]).Should().BeFalse();
        CarcassStockRule.Covers(PartA, 0, [(PartA, 6), (Other, 100)]).Should().BeTrue("товар не с этой туши не в счёт");
    }

    [Fact]
    public void CarcassesLinkedByCommonPart_WeightIsSummed()
    {
        ServerCarcasses.SetForTests([Carcass("c1", 3m, true, PartA), Carcass("c2", 4m, true, PartA, PartC)]);
        CarcassStockRule.Covers(PartA, 0, [(PartA, 3), (PartC, 4)]).Should().BeTrue("7 кг на 3 + 4 кг туш");
        CarcassStockRule.Covers(PartC, 0, [(PartA, 3), (PartC, 4.5)]).Should().BeFalse("7,5 кг больше 7");
    }

    [Fact]
    public void UnknownCarcassWeight_ServerDecides()
    {
        ServerCarcasses.SetForTests([Carcass("c1", null, true, PartA)]);
        CarcassStockRule.Covers(PartA, 500, [(PartA, 500)]).Should().BeTrue();
    }

    [Fact]
    public void ModuleOff_NoCarcasses()
    {
        ServerCarcasses.SetForTests([Carcass("c1", 10m, true, PartA)]);
        ServerCarcasses.ModuleOverrideForTests = false;
        CarcassStockRule.Covers(PartA, 1, []).Should().BeFalse();
    }
}
