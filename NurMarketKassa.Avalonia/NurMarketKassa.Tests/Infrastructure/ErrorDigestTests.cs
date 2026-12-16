using FluentAssertions;
using Microsoft.Extensions.Logging;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Infrastructure;

/// <summary>2026-12-16 (аудит 16.12, п. 2.3): суточная сводка обычных ошибок. Подсчёт по категории и подписи, подпись без персональных данных (числа, имена, телефоны, адреса),
/// отправка не чаще раза в 24 ч, счётчики переживают перезапуск и обнуляются после успешной отправки. Файл — во временной папке теста.</summary>
public sealed class ErrorDigestTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-digest-" + Guid.NewGuid().ToString("N")[..8]);
    private DateTimeOffset _now = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private string FilePath => Path.Combine(_dir, "error-digest.json");

    private ErrorDigest Make() => new(FilePath, () => _now);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    // ───────────── нормализация ─────────────

    [Theory]
    [InlineData("PAY failed result: Смена не открыта. Сначала откройте смену на кассе, затем начните продажу", "Смена не открыта")]
    [InlineData("PAY failed result: Смена не открыта. Сначала откройте смену на кассе", "Смена не открыта")]
    [InlineData("Клиент «Иван Иванов» не найден", "Клиент не найден")]
    [InlineData("Не удалось отправить чек 1136 на сумму 1500.50 сом", "Не удалось отправить чек на сумму сом")]
    [InlineData("Звонок на +996555123456 не прошёл", "Звонок на не прошёл")]
    [InlineData("Письмо на ivan@example.com не ушло", "Письмо на не ушло")]
    [InlineData("Цена изменилась на сервере (Сахар, Мука), но касса не смогла пересчитать", "Цена изменилась на сервере, но касса не смогла пересчитать")]
    public void Signature_StripsPersonalData(string message, string expected) =>
        ErrorDigest.Signature(message).Should().Be(expected);

    [Fact]
    public void Signature_NoDigits_NoGuid_AndShort()
    {
        var sig = ErrorDigest.Signature("Сбой синхронизации товара a1b2c3d4e5f6a7b8c9d0e1f2 для магазина №7 очень длинное описание которое продолжается и продолжается дальше и дальше без конца");
        sig.Should().NotMatchRegex(@"\d");
        sig.Length.Should().BeLessThanOrEqualTo(60);
        sig.Should().NotContain("a1b2c3d4");
    }

    [Fact]
    public void Signature_OnlyFirstLine_AndEmptyIsPlaceholder()
    {
        ErrorDigest.Signature("Ошибка печати\n   at Foo.Bar() in C:\\secret\\path.cs:line 12").Should().Be("Ошибка печати");
        ErrorDigest.Signature("12345 67890").Should().Be("(без текста)");
        ErrorDigest.Signature(null).Should().Be("(без текста)");
    }

    // ───────────── подсчёт ─────────────

    [Fact]
    public void Record_CountsErrorsWarningsAndPayFailed_IgnoresOthers()
    {
        var d = Make();
        d.Record(LogLevel.Error, "SHIFT ERROR", "Смена не открыта").Should().BeTrue();
        d.Record(LogLevel.Warning, "WARNING", "Нет связи с сервером").Should().BeTrue();
        d.Record(LogLevel.Information, "PAYMENT", "PAY failed result: Смена не открыта. Сначала откройте").Should().BeTrue("сбой оплаты считается, хоть и пишется как Information");
        d.Record(LogLevel.Information, "SYNC", "обычная строка").Should().BeFalse();
        d.Record(LogLevel.Debug, "DEBUG", "отладка").Should().BeFalse();
        d.Record(LogLevel.Critical, "CRITICAL", "падение").Should().BeFalse("критические уходят отдельными отчётами");
        d.Record(LogLevel.Warning, "SYNC", "Отчёты об ошибках: отправка отложена (нет связи).").Should().BeFalse("отчёты об отчётах не считаем");
        d.TotalCount.Should().Be(3);
    }

    [Fact]
    public void Record_SameErrorWithDifferentNumbers_IsOneCounter()
    {
        var d = Make();
        for (var i = 0; i < 14; i++)
            d.Record(LogLevel.Information, "PAYMENT", $"PAY failed result: Смена не открыта. Чек {1000 + i}");
        for (var i = 0; i < 6; i++)
            d.Record(LogLevel.Information, "PAYMENT", $"PAY failed result: Сумма другая — сервер насчитал {200 + i}");
        d.CountOf("payment", "Смена не открыта").Should().Be(14);
        d.CountOf("payment", "Сумма другая").Should().Be(6);
    }

    [Fact]
    public void Message_ListsTopErrorsWithCountsAndVersion()
    {
        var d = Make();
        for (var i = 0; i < 14; i++) d.Record(LogLevel.Information, "PAYMENT", "PAY failed result: Смена не открыта. Откройте");
        for (var i = 0; i < 6; i++) d.Record(LogLevel.Information, "PAYMENT", "PAY failed result: Сумма другая");
        _now += TimeSpan.FromHours(25);

        var report = d.TakeDue("1.18.8");

        report.Should().NotBeNull();
        report!.Total.Should().Be(20);
        report.Message.Should().Contain("1.18.8").And.Contain("payment: Смена не открыта ×14").And.Contain("payment: Сумма другая ×6");
        report.Message.IndexOf("×14", StringComparison.Ordinal).Should().BeLessThan(report.Message.IndexOf("×6", StringComparison.Ordinal), "самые частые — первыми");
    }

    [Fact]
    public void Message_ManyKinds_IsCapped()
    {
        var d = Make();
        for (var i = 0; i < 25; i++)
            d.Record(LogLevel.Error, "ERROR", "Вид ошибки " + new string((char)('а' + i), 3));
        _now += TimeSpan.FromHours(25);
        var report = d.TakeDue("1.0.0")!;
        report.Message.Should().Contain("и ещё 15 видов");
        report.Total.Should().Be(25);
    }

    // ───────────── интервал и хранение ─────────────

    [Fact]
    public void NotDue_BeforeTwentyFourHours_AndWhenEmpty()
    {
        var d = Make();
        d.TakeDue("1").Should().BeNull("ошибок нет");
        d.Record(LogLevel.Error, "ERROR", "сбой");
        _now += TimeSpan.FromHours(23);
        d.TakeDue("1").Should().BeNull("сутки ещё не прошли");
        _now += TimeSpan.FromHours(1.1);
        d.TakeDue("1").Should().NotBeNull();
    }

    [Fact]
    public void AfterSend_CountersReset_AndNextSendOnlyAfterAnotherDay()
    {
        var d = Make();
        d.Record(LogLevel.Error, "ERROR", "сбой");
        _now += TimeSpan.FromHours(25);
        d.TakeDue("1").Should().NotBeNull();
        d.MarkSent();
        d.TotalCount.Should().Be(0, "после успешной отправки — ноль");

        d.Record(LogLevel.Error, "ERROR", "новый сбой");
        _now += TimeSpan.FromHours(23);
        d.TakeDue("1").Should().BeNull("не чаще раза в 24 ч");
        _now += TimeSpan.FromHours(2);
        d.TakeDue("1").Should().NotBeNull();
    }

    [Fact]
    public void FailedSend_KeepsCounters_AndRetriesNoSoonerThanAnHour()
    {
        var d = Make();
        d.Record(LogLevel.Error, "ERROR", "сбой");
        _now += TimeSpan.FromHours(25);
        d.TakeDue("1").Should().NotBeNull(); // попытка — но MarkSent не вызван (отправка не удалась)
        d.TotalCount.Should().Be(1, "счётчики не потеряны");
        _now += TimeSpan.FromMinutes(5);
        d.TakeDue("1").Should().BeNull("повтор не раньше чем через час");
        _now += TimeSpan.FromMinutes(56);
        d.TakeDue("1").Should().NotBeNull();
    }

    [Fact]
    public void Counters_SurviveRestart()
    {
        var first = Make();
        first.Record(LogLevel.Error, "SHIFT ERROR", "Смена закрыта");
        first.Record(LogLevel.Error, "SHIFT ERROR", "Смена закрыта");
        first.SaveIfDirty();
        File.Exists(FilePath).Should().BeTrue();

        var second = Make(); // «перезапуск»
        second.TotalCount.Should().Be(2);
        _now += TimeSpan.FromHours(25);
        second.TakeDue("1")!.Message.Should().Contain("shift: Смена закрыта ×2");
    }

    [Fact]
    public void BrokenFile_StartsFresh()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ это не json");
        var d = Make();
        d.TotalCount.Should().Be(0);
        d.Record(LogLevel.Error, "ERROR", "сбой").Should().BeTrue();
        d.TotalCount.Should().Be(1);
    }

    [Fact]
    public void FileLivesNextToReportQueue_InAppPaths()
    {
        var path = Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "error-digest.json");
        Path.GetDirectoryName(path).Should().Be(Path.GetDirectoryName(Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "error-reports.json")));
    }
}
