using FluentAssertions;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-13 (Sunmi T2 Mini «каждое нажатие 2–3 с», ADB нет): строки диагностики видны в окне «Логи и ошибки».</summary>
public class LogsDiagnosticLinesTests
{
    [Theory]
    [InlineData("Отрисовка: настройка «—», реально ПРОГРАММНАЯ (на процессоре)", true)]
    [InlineData("[UI] Интерфейс не отвечал около 2400 мс (подвисание).", true)]
    [InlineData("Железо: ядер 4, память 1900 МБ", true)]
    [InlineData("до первого окна кассира (касса): 14.2 с от запуска процесса", true)]
    [InlineData("Android: память 1900 МБ, класс кучи 256 МБ", true)]
    [InlineData("Синхронизация каталога: 300 товаров", false)]
    [InlineData("шаг «вход»: 3.10 с от запуска (+0.40 с)", false)]
    public void Diagnostic_lines_are_recognized(string message, bool expected) =>
        NurMarketKassa.AvaloniaHost.Views.LogsAndErrorsWindow.IsDiagnosticLine(message).Should().Be(expected);
}
