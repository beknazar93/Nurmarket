using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Coupons;

/// <summary>2026-12-17 (аудит: хэш купона без соли): новые купоны хэшируются с солью компании, а уже выданные (хэш v1 без соли) продолжают проверяться — на любой кассе.</summary>
public sealed class CouponSaltTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private const string Code = "NMC7K2M9XQ4HA";
    private const string Company = "company-42";

    private static CouponRegistry.IssueSpec Spec() => new(true, 10, 3, 30, null, null, null, null, null);

    [Fact]
    public void Hash_WithSalt_DiffersFromLegacy_AndBetweenCompanies()
    {
        var legacy = CouponCode.Hash(Code);
        var salted = CouponCode.Hash(Code, Company);
        salted.Should().NotBe(legacy).And.HaveLength(32);
        CouponCode.Hash(Code, "company-43").Should().NotBe(salted, "одинаковый код в другой компании даёт другой хэш");
        CouponCode.Hash(Code, Company).Should().Be(salted).And.Be(CouponCode.Hash(Code.ToLowerInvariant(), "  " + Company + " "), "регистр кода и пробелы вокруг соли не важны");
        CouponCode.Hash(Code, null).Should().Be(legacy);
        CouponCode.Hash(Code, "  ").Should().Be(legacy, "пустая соль = прежний хэш");
        CouponCode.Hash(Code, Company).Should().NotContain("7K2M");
    }

    [Fact]
    public void LegacyHash_IsUnchanged_SoCouponsIssuedBeforeStillMatch()
    {
        // значение посчитано прежней формулой SHA-256("NMC|v1|КОД")[0..16): менять его нельзя — иначе выданные купоны перестанут находиться
        CouponCode.Hash(Code).Should().Be(
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("NMC|v1|" + Code)), 0, 16).ToLowerInvariant());
    }

    [Fact]
    public void NewCoupon_IsStoredSalted_AndFoundWithSalt_ButNotWithoutIt()
    {
        var (list, code, record) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(), Now, salt: Company);
        record.Hash.Should().Be(CouponCode.Hash(code, Company)).And.NotBe(CouponCode.Hash(code));

        CouponRegistry.Verify(code, list, Now, _ => 0, null, Company).Status.Should().Be(CouponStatus.Ok);
        CouponRegistry.Verify(code, list, Now, _ => 0, null, "other-company").Status.Should().Be(CouponStatus.Unknown, "чужая соль — купон не найден");
        CouponRegistry.Verify(code, list, Now, _ => 0, null).Status.Should().Be(CouponStatus.Unknown, "без соли новый купон не найти");
    }

    [Fact]
    public void OldCoupon_IssuedWithoutSalt_StillVerifies_WhenTheCashRegisterHasASalt()
    {
        // купон выдан до соли (запись реестра с хэшом v1), касса уже знает id компании
        var (list, code, _) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(), Now);
        list[0].Hash.Should().Be(CouponCode.Hash(code));

        var check = CouponRegistry.Verify(code, list, Now, _ => 0, null, Company);
        check.Status.Should().Be(CouponStatus.Ok);
        check.Left.Should().Be(3);
        CouponRegistry.Verify(code, list, Now, _ => 3, null, Company).Status.Should().Be(CouponStatus.Exhausted, "остальные правила прежние");
    }

    [Fact]
    public void MixedRegistry_OldAndNewCouponsWorkTogether_ThroughJson()
    {
        var (afterOld, oldCode, _) = CouponRegistry.Issue(new List<CouponRecord>(), Spec(), Now.AddDays(-10));
        var (afterNew, newCode, _) = CouponRegistry.Issue(afterOld, Spec(), Now, salt: Company);
        var parsed = CouponRegistry.Parse(CouponRegistry.Serialize(afterNew));

        parsed.Should().HaveCount(2);
        CouponRegistry.Verify(oldCode, parsed, Now, _ => 0, null, Company).Status.Should().Be(CouponStatus.Ok);
        CouponRegistry.Verify(newCode, parsed, Now, _ => 0, null, Company).Status.Should().Be(CouponStatus.Ok);
    }

    [Fact]
    public void AcceptedHashes_WithoutSalt_IsJustLegacy()
    {
        CouponCode.AcceptedHashes(Code, null).Should().Equal(CouponCode.Hash(Code));
        CouponCode.AcceptedHashes(Code, Company).Should().Equal(CouponCode.Hash(Code, Company), CouponCode.Hash(Code));
    }
}
