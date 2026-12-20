using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Ui;

/// <summary>2026-12-19 (меню «Основное», решение владельца): состав режима и правило умолчания. Чистая логика без файлов и интерфейса —
/// настоящие настройки не трогаются (запуск только через tools/qa/test-safe.ps1).</summary>
public sealed class OwnerMenuModeTests
{
    [Fact]
    public void Main_HasTwelveUniqueItems_WithTheEssentials()
    {
        OwnerMenuMode.MainKeys.Should().HaveCount(12);
        OwnerMenuMode.MainKeys.Should().OnlyHaveUniqueItems();
        OwnerMenuMode.MainKeys.Should().Contain(new[] { "overview", "warehouse", "purchases", "salesfinance", "debts", "analytics", "clients", "salary", "marketplace", "aiadvisor", "settings" });
    }

    [Theory]
    [InlineData("overview", true)]
    [InlineData("SETTINGS", true)]
    [InlineData("exit", true)]          // «Выйти на рабочий стол» остаётся на виду в любом режиме
    [InlineData("stockturnover", true)] // подключён владельцем в Маркетплейсе — остаётся в «Отчётах»
    [InlineData("cashcontrol", true)]
    [InlineData("coupons", false)]
    [InlineData("promotions", false)]
    [InlineData("siteorders", false)]
    [InlineData("support", false)]
    public void IsMainKey_SeparatesMainFromMore(string key, bool main) => OwnerMenuMode.IsMainKey(key).Should().Be(main);

    [Theory]
    // сохранённый выбор владельца — главнее всего
    [InlineData("basic", false, false, true)]
    [InlineData("basic", true, true, true)]
    [InlineData("full", true, false, false)]
    [InlineData("FULL", true, false, false)]
    // нет настройки: новая установка (файла настроек до запуска не было) — «Основное»
    [InlineData(null, true, false, true)]
    [InlineData("", true, false, true)]
    // нет настройки, но файл настроек уже был (работающий клиент, обновление) — «Всё меню», обновление ничего не отнимает
    [InlineData(null, false, false, false)]
    // файл был, но не прочитался — тоже «Всё меню», ни при каких условиях не «Основное»
    [InlineData(null, false, true, false)]
    [InlineData(null, true, true, false)]
    public void ResolveBasic_Defaults(string? saved, bool freshInstall, bool settingsUnread, bool expectedBasic) =>
        OwnerMenuMode.ResolveBasic(saved, freshInstall, settingsUnread).Should().Be(expectedBasic);
}
