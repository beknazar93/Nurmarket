using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Infrastructure;

/// <summary>2026-12-16 (ответ Умара): сервер отклонял отчёты об ошибках с нулевыми байтами в context — касса их вычищает (кроме \n, \r, \t).</summary>
public sealed class ErrorReportCleanTests
{
    [Fact]
    public void Clean_ReplacesNullAndControlChars_KeepsNewlinesAndTabs()
    {
        var cleaned = ErrorReportService.Clean("весы\0\0ответ\u0001\u001b[0m\tстрока\r\nдальше");
        cleaned.Should().NotContain("\0").And.NotContain("\u0001").And.NotContain("\u001b");
        cleaned.Should().Contain("\t").And.Contain("\r\n").And.Contain("весы").And.Contain("дальше");
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("обычный текст", "обычный текст")]
    public void Clean_LeavesNormalTextAsIs(string? input, string expected) =>
        ErrorReportService.Clean(input).Should().Be(expected);
}
