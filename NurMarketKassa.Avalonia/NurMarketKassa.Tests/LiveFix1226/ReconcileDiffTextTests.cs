using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.LiveFix1226;

/// <summary>2026-12-26 (живая проверка «Сверки отчётов»): вместо технической фразы «разница неизвестна (сервер не прислал сумму)» — простые слова.</summary>
public sealed class ReconcileDiffTextTests
{
    [Fact]
    public void UnknownDiff_IsPlainLanguage()
    {
        var text = OwnerReportRules.ReconcileDiffText(JsonDocument.Parse("""{"ok":false}""").RootElement);
        text.Should().Be("не сходится, сумма расхождения неизвестна");
        text.Should().NotContain("сервер не прислал");
    }
}
