using FluentAssertions;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Printing;

/// <summary>2026-12-28 (бэкенд): название магазина по центру и на бумаге; пробная печать — настоящий чек продажи из полей настроек.</summary>
[Collection("UserPreferences")]
public sealed class ReceiptCenterAndTestPrintTests
{
    private static readonly ReceiptHeader Header = new(true, "Лавка", false, null, true, "ул. Мира, 1", true, true);

    private static string Centered(string text, int width) => new string(' ', (width - text.Length) / 2) + text;

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void Test_print_reaches_printer_with_centered_name_title_and_address(int paper)
    {
        var width = ReceiptPaperProfile.GetCharWidth(paper);
        var saved = UserPreferences.Instance.StoreName;
        var savedTemplate = UserPreferences.Instance.ReceiptTemplateJson;
        UserPreferences.Instance.ReceiptTemplateJson = null;
        try
        {
            var text = ReceiptSample.BuildTestPrint(Header, paper, width, compact: false);
            var lines = ReceiptSample.PreviewText(text, width).Split('\n');

            lines.Should().Contain(Centered("МАРКЕТ - ЛАВКА", width)).And.Contain(Centered("ТОВАРНЫЙ ЧЕК", width))
                .And.Contain(Centered("УЛ. МИРА, 1", width));
            lines.Should().Contain("КИРИЛЛИЦА:");
            UserPreferences.Instance.StoreName.Should().Be(saved, "поля пробной печати не пишутся в настройки");
        }
        finally
        {
            UserPreferences.Instance.ReceiptTemplateJson = savedTemplate;
        }
    }
}
