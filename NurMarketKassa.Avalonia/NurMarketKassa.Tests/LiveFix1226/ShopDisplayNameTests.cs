using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.LiveFix1226;

/// <summary>2026-12-26 (живая проверка программы владельца на NBS): название магазина в текстах клиентам (рассылка, купон, напоминание о долге) —
/// название компании NurCRM, а не название из настроек чека («Бул «Market» дүкөнү» вместо NBS).</summary>
[Collection("ServerAddonsStatic")]
public sealed class ShopDisplayNameTests : IDisposable
{
    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string _previousStore = UserPreferences.Instance.StoreName;

    private static void SetCompany(CompanyDto? c) =>
        typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, c);

    public void Dispose()
    {
        SetCompany(_previousCompany);
        UserPreferences.Instance.StoreName = _previousStore;
    }

    [Fact]
    public void CompanyName_WinsOverReceiptStoreName()
    {
        UserPreferences.Instance.StoreName = "Market";
        SetCompany(new CompanyDto { Id = "c-nbs", Name = " NBS " });
        CompanyInfoService.ShopDisplayName().Should().Be("NBS");
        CouponPrint.CardOf(new CouponRecord(), "NMC2ABCDEFGHJ", 1, new CouponTemplate(), null).Store.Should().Be("NBS", "образец купона — с названием компании");
    }

    [Fact]
    public void NoCompanyYet_FallsBackToReceiptStoreName()
    {
        UserPreferences.Instance.StoreName = "Market";
        SetCompany(null);
        CompanyInfoService.ShopDisplayName().Should().Be("Market");
        SetCompany(new CompanyDto { Id = "c-nbs", Name = "  " });
        CompanyInfoService.ShopDisplayName().Should().Be("Market");
    }
}
