using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-06 (аудит 06.12, волна A): тексты сбоя файла, устройства и слов сервера вместо сырого <c>ex.Message</c>. Сырой текст .NET (английский, пути, коды) на экран не попадает;
/// причина (диск/связь/сервер) и совет «что делать» — есть.</summary>
public sealed class FriendlyFailureTextTests
{
    private const string Raw = "The process cannot access the file 'C:\\Users\\kassa\\report.xlsx' because it is being used by another process.";

    [Fact]
    public void FileFailureText_IoError_NamesCauseAndAdvice_NotRawText()
    {
        var text = ServerOutageMonitor.FileFailureText(new IOException(Raw));
        text.Should().NotContain("report.xlsx").And.NotContain("process").And.NotBeNullOrWhiteSpace();
        ServerOutageMonitor.FileFailureText(new UnauthorizedAccessException(Raw)).Should().Be(text, "доступ запрещён и занятый файл — одна причина для кассира");
    }

    [Fact]
    public void FileFailureText_UnknownError_AsksToRepeat_AndKeepsOwnRussianMessages()
    {
        var generic = ServerOutageMonitor.FileFailureText(new FormatException("Input string was not in a correct format."));
        generic.Should().NotContain("Input string").And.NotBeNullOrWhiteSpace();
        ServerOutageMonitor.FileFailureText(new InvalidOperationException("Не выбран поставщик.")).Should().Be("Не выбран поставщик.", "свои сообщения программы на языке кассы показываем как есть");
    }

    [Fact]
    public void DeviceFailureText_ConnectionLoss_IsNotCalledServerOutage()
    {
        var text = ServerOutageMonitor.DeviceFailureText(new System.Net.Sockets.SocketException(10061));
        text.Should().NotContain("NurCRM", "обрыв связи с весами — не «сервер NurCRM недоступен»");
        text.Should().NotBe(ServerOutageMonitor.DeviceFailureText(new FormatException("x")), "обрыв связи и неопознанный сбой устройства объясняются по-разному");
        ServerOutageMonitor.DeviceFailureText(new TimeoutException(Raw)).Should().Be(text);
    }

    [Fact]
    public void ServerDetailText_ShortRussianServerText_PassesThrough_TechnicalTextDoesNot()
    {
        ServerOutageMonitor.ServerDetailText("  Нельзя изменить поле: период закрыт.  ").Should().Be("Нельзя изменить поле: период закрыт.");
        var fallback = ServerOutageMonitor.ServerDetailText("System.Net.Http.HttpRequestException: An error occurred while sending the request.");
        fallback.Should().NotContain("HttpRequestException").And.NotBeNullOrWhiteSpace();
        ServerOutageMonitor.ServerDetailText(null).Should().Be(fallback);
        ServerOutageMonitor.ServerDetailText(new string('я', 400)).Should().Be(fallback, "слишком длинное — тоже не на экран");
    }
}
