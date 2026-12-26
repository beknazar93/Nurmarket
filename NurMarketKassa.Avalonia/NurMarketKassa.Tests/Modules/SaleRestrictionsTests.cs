using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Modules;

/// <summary>2026-12-25 (модуль «Касса Плюс», сравнение с UMAG п. 6): запреты продажи — 18+, «по часам» через полночь, хранение в общих настройках магазина,
/// журнал обхода по PIN, выключенный модуль = касса ничего не проверяет. Без сети и без боевых данных.</summary>
[Collection("ServerAddonsStatic")]
public sealed class SaleRestrictionsTests : IDisposable
{
    private readonly string? _previousJson = UserPreferences.Instance.SaleRestrictionsJson;

    public SaleRestrictionsTests()
    {
        SaleRestrictionFeature.ForTests = null;
        FuncModules.SetForTests(null);
        CompanyModules.SetForTests(null);
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 15);
    }

    public void Dispose()
    {
        SaleRestrictionFeature.ForTests = null;
        FuncModules.Reset();
        CompanyModules.SetForTests(null);
        FuncModuleAccess.AppVersionOverride = null;
        ServerClock.SetSkewForTests(null);
        UserPreferences.Instance.SaleRestrictionsJson = _previousJson;
    }

    private static SaleRestrictionSettings Rules() => new()
    {
        AdultCategories = { "Алкоголь", "Табак" },
        AdultProducts = { new SaleRestrictionProduct { Id = "energy-1", Name = "Энергетик" } },
        Hours =
        {
            new SaleHoursRule { From = "23:00", To = "08:00", Categories = { "Алкоголь" }, Products = { new SaleRestrictionProduct { Id = "beer-7", Name = "Пиво" } } },
        },
    };

    private static DateTime At(int h, int m) => new(2026, 12, 25, h, m, 0);

    [Theory]
    [InlineData(23, 0, true)]
    [InlineData(23, 59, true)]
    [InlineData(0, 0, true)]
    [InlineData(7, 59, true)]
    [InlineData(8, 0, false)]
    [InlineData(12, 0, false)]
    [InlineData(22, 59, false)]
    public void Hours_rule_crosses_midnight(int h, int m, bool blocked)
    {
        SaleRestrictions.Check(Rules(), "x", "алкоголь", At(h, m)).Blocked.Should().Be(blocked, $"{h:00}:{m:00}");
    }

    [Fact]
    public void Daytime_window_and_whole_day()
    {
        SaleRestrictions.InWindow(9 * 60, 18 * 60, 8 * 60 + 59).Should().BeFalse();
        SaleRestrictions.InWindow(9 * 60, 18 * 60, 9 * 60).Should().BeTrue();
        SaleRestrictions.InWindow(9 * 60, 18 * 60, 18 * 60).Should().BeFalse();
        SaleRestrictions.InWindow(0, 0, 13 * 60).Should().BeTrue("с 00:00 до 00:00 — весь день");
    }

    [Fact]
    public void Adult_by_category_ignoring_case_or_by_product()
    {
        var rules = Rules();
        SaleRestrictions.Check(rules, "p1", "  табак ", At(12, 0)).Adult.Should().BeTrue();
        SaleRestrictions.Check(rules, "energy-1", "Напитки", At(12, 0)).Adult.Should().BeTrue();
        var bread = SaleRestrictions.Check(rules, "bread", "Хлеб", At(23, 30));
        bread.Any.Should().BeFalse("хлеб без ограничений и ночью");
        var beer = SaleRestrictions.Check(rules, "beer-7", "Напитки", At(2, 0));
        beer.Blocked.Should().BeTrue("товар в правиле по часам");
        beer.Adult.Should().BeFalse();
    }

    [Fact]
    public void Times_are_parsed_strictly()
    {
        SaleRestrictions.TryParseTime("23:00", out var a).Should().BeTrue();
        a.Should().Be(23 * 60);
        SaleRestrictions.TryParseTime("8", out var b).Should().BeTrue();
        b.Should().Be(8 * 60);
        SaleRestrictions.TryParseTime("8.30", out var c).Should().BeTrue();
        c.Should().Be(8 * 60 + 30);
        SaleRestrictions.TryParseTime("24:00", out _).Should().BeFalse();
        SaleRestrictions.TryParseTime("12:60", out _).Should().BeFalse();
        SaleRestrictions.TryParseTime("abc", out _).Should().BeFalse();
    }

    [Fact]
    public void Round_trip_and_broken_json_means_no_rules()
    {
        var json = SaleRestrictions.Serialize(Rules());
        json.Should().NotBeNull();
        var back = SaleRestrictions.Parse(json);
        back.AdultCategories.Should().BeEquivalentTo("Алкоголь", "Табак");
        back.Hours.Should().ContainSingle().Which.From.Should().Be("23:00");
        back.Hours[0].Products.Should().ContainSingle(p => p.Id == "beer-7");
        SaleRestrictions.Parse("{not json").IsEmpty.Should().BeTrue();
        SaleRestrictions.Parse(null).IsEmpty.Should().BeTrue();
        SaleRestrictions.Serialize(new SaleRestrictionSettings()).Should().BeNull("пустые правила в облако не уходят");
    }

    [Fact]
    public void Rules_are_a_shared_company_setting()
    {
        typeof(UserPreferences).GetProperty(SaleRestrictions.CloudKey).Should().NotBeNull();
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Infrastructure", "Services", "SettingsCloudSync.cs")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        File.ReadAllText(Path.Combine(dir!.FullName, "NurMarketKassa.Infrastructure", "Services", "SettingsCloudSync.cs")).Should().Contain("SaleRestrictions.CloudKey");
    }

    /// <summary>2026-12-26 (аудит кассы, п.5): поправка, при которой «сейчас» в поясе магазина (Бишкек) — <paramref name="hour"/>:00 сегодняшнего дня магазина, какой бы ни был пояс ПК.</summary>
    private static TimeSpan ShopSkew(int hour)
    {
        var shopNow = ServerClock.ShopTimeFor(DateTimeOffset.UtcNow);
        return shopNow.Date.AddHours(hour) - shopNow;
    }

    [Fact]
    public void Shop_time_is_bishkek_not_pc_zone()
    {
        ServerClock.ShopTimeFor(new DateTimeOffset(2026, 12, 26, 17, 0, 0, TimeSpan.Zero)).Should().Be(new DateTime(2026, 12, 26, 23, 0, 0), "Бишкек — UTC+6");
        ServerClock.ShopTimeFor(new DateTimeOffset(2026, 12, 26, 18, 30, 0, TimeSpan.Zero)).Should().Be(new DateTime(2026, 12, 27, 0, 30, 0));
        ServerClock.ShopZone.GetUtcOffset(DateTime.UtcNow).Should().Be(TimeSpan.FromHours(6));
    }

    [Fact]
    public void Module_off_means_till_checks_nothing()
    {
        UserPreferences.Instance.SaleRestrictionsJson = SaleRestrictions.Serialize(Rules());
        ServerClock.SetSkewForTests(ShopSkew(2)); // «сейчас» по серверу — 02:00
        SaleRestrictionFeature.IsAvailable.Should().BeFalse("ответа сервера по модулям нет");
        SaleRestrictions.CheckNow("beer-7", "Алкоголь").Any.Should().BeFalse("без модуля «Касса Плюс» всё как раньше");

        KassaPlus(enabled: false);
        SaleRestrictions.CheckNow("beer-7", "Алкоголь").Any.Should().BeFalse("модуль не подключён");
    }

    [Fact]
    public void Module_on_checks_by_server_clock()
    {
        UserPreferences.Instance.SaleRestrictionsJson = SaleRestrictions.Serialize(Rules());
        KassaPlus(enabled: true);
        SaleRestrictionFeature.IsAvailable.Should().BeTrue();

        ServerClock.SetSkewForTests(ShopSkew(2)); // сервер: 02:00 — запрет действует, какие бы ни были часы ПК
        var night = SaleRestrictions.CheckNow("beer-7", "Алкоголь");
        night.Blocked.Should().BeTrue();
        night.Adult.Should().BeTrue();

        ServerClock.SetSkewForTests(ShopSkew(13)); // сервер: 13:00
        var day = SaleRestrictions.CheckNow("beer-7", "Алкоголь");
        day.Blocked.Should().BeFalse();
        day.Adult.Should().BeTrue("18+ — в любое время");
    }

    [Fact]
    public void Pin_bypass_has_own_journal_name_and_does_not_touch_senior_pin_rules()
    {
        FraudText.ActionName(nameof(GuardAction.SaleRestriction)).Should().NotBe(nameof(GuardAction.SaleRestriction), "в журнале — понятное название");
        var rules = new ActionGuardRules { Enabled = true };
        ActionGuardPolicy.NeedsPin(GuardAction.SaleRestriction, 0, rules).Should().BeFalse("обход запрета спрашивает PIN сам, правила «PIN старшего» его не включают");
    }

    [Fact]
    public void Blocked_text_says_why_and_when()
    {
        var text = SaleRestrictions.BlockedText("Пиво", Rules().Hours[0]);
        text.Should().Contain("23:00").And.Contain("08:00").And.Contain("Пиво");
    }

    private static void KassaPlus(bool enabled) =>
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(JsonDocument.Parse(
            "{\"plan\":\"standard\",\"items\":[{\"id\":\"kassa_plus\",\"enabled\":" + (enabled ? "true" : "false") + ",\"source\":\"added\",\"monthly\":\"200.00\"}]}").RootElement));
}
