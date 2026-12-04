using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Security;

/// <summary>2026-12-04 (1.18.2, задача 7): текст «ошибка / предложение» — версия, программа, сфера и описание; пароли, ключи, телефоны, почта и карты закрыты,
/// штрихкоды и суммы остаются.</summary>
public sealed class FeedbackTextTests
{
    [Theory] // 2026-12-04: Windows 11 представляется как 10.0.22000
    [InlineData("10.0.22000", "Windows 11")]
    [InlineData("10.0.26100", "Windows 11")]
    [InlineData("10.0.19045", "Windows 10")]
    [InlineData("6.1.7601", "Windows 6.1")]
    public void WindowsName_ByBuild(string version, string expected) => FeedbackText.WindowsName(Version.Parse(version)).Should().Be(expected);

    [Fact]
    public void Build_HasVersionSphereKindAndDescription()
    {
        var text = FeedbackText.Build(FeedbackKind.Idea, "  Хочу печать ценников из прихода  ", "1.18.2", "Продуктовый", "Windows 10.0.22000");
        text.Should().Contain("NurCRM 1.18.2").And.Contain("Windows 10.0.22000").And.Contain("Сфера: Продуктовый").And.Contain("Предложение").And.EndWith("Хочу печать ценников из прихода");
        FeedbackText.Build(FeedbackKind.Problem, "x", "1", "y", "z").Should().Contain("Сообщение об ошибке");
    }

    [Theory]
    [InlineData("Покупатель +996 555 123 456 не получил чек", "555 123")]
    [InlineData("звоните 0700 12 34 56", "0700 12")]
    [InlineData("почта buyer.name@mail.ru", "buyer.name")]
    [InlineData("пароль: Qwerty123 не подходит", "Qwerty123")]
    [InlineData("PIN=4821", "4821")]
    [InlineData("сырсөз: zxc-999", "zxc-999")]
    [InlineData("карта 4169 7388 1234 5678 не прошла", "7388 1234")]
    [InlineData("Authorization: Bearer abcdef.ghijkl.mnopqr", "ghijkl")]
    public void Clean_MasksSecretsAndCustomerData(string input, string mustDisappear) =>
        FeedbackText.Clean(input).Should().NotContain(mustDisappear);

    [Theory]
    [InlineData("Товар 4700000123457 не пробивается")]
    [InlineData("Сумма 12 500,50 сом, чек №2204 от 04.12.2026 14:35")]
    [InlineData("Пароль не подходит на экране входа")]
    public void Clean_KeepsOrdinaryText(string input) => FeedbackText.Clean(input).Should().Be(input);

    [Fact]
    public void Clean_LimitsLength_AndUrlGoesToSupportNumber()
    {
        FeedbackText.Clean(new string('я', 5000)).Length.Should().Be(FeedbackText.MaxDescription);
        FeedbackText.WhatsAppUrl("Привет & пока").Should().StartWith("https://wa.me/996221068796?text=").And.Contain("%26");
    }
}
