using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-11 (владелец про «Своё»: «абонплата 500 сом начинается, остальное собирается вручную, и после сборки образуется абонплата»): итог сборки = база «Своё» (каталог сервера)
/// + monthly выбранных функций. Цены только серверные; нет цены — «цена уточняется», итог без этой строки и с пометкой. Столбец «Своё» в таблице тарифа = база + «по выбору».</summary>
[Collection("ServerAddonsStatic")]
public sealed class TariffCustomPlanBuildTests : IDisposable
{
    public void Dispose()
    {
        PublicModules.SetForTests(null);
        TariffApi.SetCatalogForTests(null);
    }

    private static TariffCatalog Catalog(decimal? customPrice) =>
        new([new TariffPlan("start", "Старт", 1300m, null), new TariffPlan("custom", "Своё", customPrice, "start")], []);

    [Fact]
    public void BasePrice_comes_from_the_server_catalog_and_is_null_when_server_did_not_send_it()
    {
        CustomPlanBuild.BasePrice(Catalog(500m)).Should().Be(500m);
        CustomPlanBuild.BasePrice(Catalog(null)).Should().BeNull("цены в коде нет: нет ответа сервера — «цена уточняется»");
        CustomPlanBuild.BasePrice(Catalog(0m)).Should().BeNull();
        CustomPlanBuild.BasePrice(null).Should().BeNull();
    }

    [Fact]
    public void Total_is_server_base_plus_monthly_of_selected_modules()
    {
        var r = CustomPlanBuild.Calc(500m, [new("Склад Про", 300m), new("Весы", 150m)]);
        r.ItemsSum.Should().Be(450m);
        r.Total.Should().Be(950m);
        r.Complete.Should().BeTrue();
        var line = CustomPlanBuild.TotalLine(r, 2);
        line.Should().Contain("500").And.Contain("450").And.Contain("950 сом/мес");
        line.Should().NotContain("уточняется");

        CustomPlanBuild.TotalLine(CustomPlanBuild.Calc(500m, []), 0).Should().Contain("= 500 сом/мес", "без выбора итог — одна база");
    }

    [Fact]
    public void Module_without_server_price_is_left_out_of_the_total_and_marked()
    {
        var r = CustomPlanBuild.Calc(500m, [new("Склад Про", 300m), new("Новая функция", null), new("Бесплатная?", 0m)]);
        r.Total.Should().Be(800m, "строки без цены в итог не входят");
        r.NoPrice.Should().BeEquivalentTo(new[] { "Новая функция", "Бесплатная?" });
        r.Complete.Should().BeFalse();
        var line = CustomPlanBuild.TotalLine(r, 3);
        line.Should().Contain("800 сом/мес").And.Contain("уточняется").And.Contain("Новая функция").And.Contain("не входит");
    }

    [Fact]
    public void Missing_base_price_is_marked_and_total_has_only_known_parts()
    {
        var r = CustomPlanBuild.Calc(null, [new("Склад Про", 300m)]);
        r.Base.Should().BeNull();
        r.Total.Should().Be(300m);
        r.Complete.Should().BeFalse();
        var line = CustomPlanBuild.TotalLine(r, 1);
        line.Should().Contain("цена уточняется").And.Contain("не получена");
        CustomPlanBuild.BaseTitle(null).Should().Contain("цена уточняется");
        CustomPlanBuild.BaseTitle(500m).Should().Contain("500 сом/мес").And.Contain("с сервера");
    }

    [Fact]
    public void Base_text_names_the_till_and_warehouse_basics_and_after_note_says_sum_becomes_the_fee()
    {
        CustomPlanBuild.BaseContents.Should().Contain("Касса + склад").And.Contain("приёмка").And.Contain("Z-отчёт");
        CustomPlanBuild.AfterBuildNote.Should().Contain("станет вашей абонплатой").And.Contain("после оплаты");
    }

    [Fact]
    public void Module_price_prefers_server_registry_then_the_price_from_the_row()
    {
        using (var doc = JsonDocument.Parse("{\"currency\":\"KGS\",\"modules\":[{\"id\":\"haggle\",\"name\":{\"ru\":\"Торг\"},\"group\":\"bazaar\",\"monthly\":\"120.00\",\"once\":\"0.00\"}]}"))
            PublicModules.SetForTests(PublicModules.Parse(doc.RootElement, out _));
        CustomPlanBuild.ModulePrice("haggle", 999m).Should().Be(120m);
        CustomPlanBuild.ModulePrice("unknown_module", 80m).Should().Be(80m);
        CustomPlanBuild.ModulePrice("unknown_module", null).Should().BeNull();
        CustomPlanBuild.ModulePrice("unknown_module", 0m).Should().BeNull();
    }

    [Fact]
    public void Custom_column_is_base_plus_by_choice_and_honest_about_what_is_not_in_the_build()
    {
        using (var doc = JsonDocument.Parse("{\"currency\":\"KGS\",\"modules\":[{\"id\":\"promotions\",\"name\":{\"ru\":\"Акции\"},\"group\":\"x\",\"monthly\":\"120.00\",\"once\":\"0.00\"}]}"))
            PublicModules.SetForTests(PublicModules.Parse(doc.RootElement, out _));
        var rows = PlanMatrix.Rows();

        PlanMatrix.CustomCell(rows.First(r => r.Kind == PlanMatrix.Kind.Base)).Should().Be("✓");
        var promo = rows.First(r => r.Modules.Contains("promotions"));
        PlanMatrix.CustomCell(promo).Should().Be("по выбору: +120 сом/мес");

        PublicModules.SetForTests(null);
        PlanMatrix.CustomCell(promo).Should().Be("по выбору: Платно — цена уточняется", "сервер цену не прислал");

        PlanMatrix.CustomCell(rows.First(r => r.Cards.Contains("shop_qr"))).Should().Be("пока нет в сборке");
        var staff = rows.Single(r => r.Kind == PlanMatrix.Kind.Text);
        PlanMatrix.CustomCell(staff).Should().Be(staff.StartText);
        foreach (var row in rows)
            PlanMatrix.CustomCell(row).Should().NotBeNullOrWhiteSpace(row.Feature).And.NotContain("Бесплатно");
    }
}
