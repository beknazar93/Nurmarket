using System.Net;
using System.Net.Http;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Updates;

/// <summary>2026-11-29 (жалоба владельца: на Linux «Проверить обновления» писало «запущено не из установленной копии…»): у Linux-архива и запуска без установщика автообновления нет, но новую версию
/// кассе узнать можно — по публичному GitHub (тег «linux-X.Y.Z», репозиторий Nurmarket-Linux). Проверяются: разбор тега, сравнение с версией сборки, разбор ответа GitHub и поведение без связи
/// (спокойная строка, без исключений и без старой красной ошибки). Сеть не используется — ответы подставные.</summary>
[Collection("UserPreferences")] // 2026-12-05: меняет общее состояние (настройки, язык, статические подмены) — не параллельно
public sealed class ManualUpdateCheckTests
{
    [Theory]
    [InlineData("linux-1.17.99", "1.17.99")]
    [InlineData("LINUX-1.17.99", "1.17.99")]
    [InlineData("v1.17.99", "1.17.99")]
    [InlineData("1.17.99", "1.17.99")]
    [InlineData("win-1.18.0", "1.18.0")]
    [InlineData("linux-1.17.99.1", "1.17.99.1")]
    [InlineData("  linux-2.0  ", "2.0")]
    public void ReleaseTag_IsParsed_WithOrWithoutPlatformPrefix(string tag, string expected)
    {
        ManualUpdateCheck.TryParseReleaseTag(tag, out var version).Should().BeTrue();
        version.Should().Be(Version.Parse(expected));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("latest")]
    [InlineData("linux-")]
    [InlineData("linux-abc")]
    [InlineData("1")]
    [InlineData("1.17.99-test")]
    [InlineData("mobile-1.18.27+28")]
    public void ReleaseTag_Garbage_IsNotAVersion(string? tag) =>
        ManualUpdateCheck.TryParseReleaseTag(tag, out _).Should().BeFalse();

    [Theory]
    [InlineData("1.17.99", "1.17.98.0", true)]
    [InlineData("1.17.99", "1.17.99.0", false)]   // сборка 1.17.99.0 и тег 1.17.99 — одна версия
    [InlineData("1.17.99", "1.17.99", false)]
    [InlineData("1.17.98", "1.17.99.0", false)]   // запущена версия новее выпуска (локальная сборка) — «обновление» не предлагаем
    [InlineData("1.18.0", "1.17.99.0", true)]
    [InlineData("1.17.99.1", "1.17.99.0", true)]
    public void IsNewer_ComparesIgnoringTrailingZero(string latest, string running, bool expected) =>
        ManualUpdateCheck.IsNewer(Version.Parse(latest), Version.Parse(running)).Should().Be(expected);

    [Fact]
    public void Parse_NewerLinuxRelease_OffersManualUpdateWithReleasePage()
    {
        var json = """{"tag_name":"linux-1.17.99","html_url":"https://github.com/beknazar93/Nurmarket-Linux/releases/tag/linux-1.17.99","assets":[{"name":"nurmarket-kassa-linux-x64-1.17.99.tar.gz"}]}""";
        var result = ManualUpdateCheck.Parse(json, new Version(1, 17, 98, 0));
        result.IsConfigured.Should().BeTrue();
        result.IsUpdateAvailable.Should().BeTrue();
        result.LatestVersion.Should().Be("1.17.99");
        result.CurrentVersion.Should().Be("1.17.98");
        result.ManualUpdateUrl.Should().Be("https://github.com/beknazar93/Nurmarket-Linux/releases/tag/linux-1.17.99");
        result.ErrorMessage.Should().BeNull("новая версия — не ошибка");
    }

    [Fact]
    public void Parse_SameVersion_SaysYouHaveTheLatest_WithoutLinkOrError()
    {
        var json = """{"tag_name":"linux-1.17.99","html_url":"https://github.com/x/y/releases/tag/linux-1.17.99"}""";
        var result = ManualUpdateCheck.Parse(json, new Version(1, 17, 99, 0));
        result.IsUpdateAvailable.Should().BeFalse();
        result.ManualUpdateUrl.Should().BeNull();
        result.ErrorMessage.Should().BeNull();
        result.CurrentVersion.Should().Be("1.17.99");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"tag_name":"nightly"}""")]
    [InlineData("""{"tag_name":null}""")]
    public void Parse_NoUsableVersion_IsNoUpdate_NotAnError(string json)
    {
        var result = ManualUpdateCheck.Parse(json, new Version(1, 17, 99, 0));
        result.IsUpdateAvailable.Should().BeFalse();
        result.ErrorMessage.Should().BeNull();
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? LastUrl { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastUrl = request.RequestUri?.ToString();
            return Task.FromResult(answer(request));
        }
    }

    private static HttpClient Client(Handler handler) => new(handler) { Timeout = TimeSpan.FromSeconds(5) };

    private const string LinuxManifest = "https://api.github.com/repos/beknazar93/Nurmarket-Linux/releases/latest";

    [Fact]
    public async Task Check_AsksTheConfiguredRepo_AndFindsNewerRelease()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"linux-1.17.99","html_url":"https://github.com/beknazar93/Nurmarket-Linux/releases/tag/linux-1.17.99"}"""),
        });
        var result = await ManualUpdateCheck.CheckAsync(LinuxManifest, new Version(1, 17, 98, 0), default, Client(handler));
        handler.LastUrl.Should().Be(LinuxManifest, "спрашивается репозиторий из настроек (для Linux — Nurmarket-Linux), без токена");
        result.IsUpdateAvailable.Should().BeTrue();
        result.ManualUpdateUrl.Should().Contain("Nurmarket-Linux");
    }

    [Fact]
    public async Task Check_NoConnection_IsACalmLine_NotAnExceptionNorTheOldInstalledCopyError()
    {
        var handler = new Handler(_ => throw new HttpRequestException("Network is unreachable"));
        var result = await ManualUpdateCheck.CheckAsync(LinuxManifest, new Version(1, 17, 98, 0), default, Client(handler));
        result.IsConfigured.Should().BeTrue();
        result.IsUpdateAvailable.Should().BeFalse();
        result.ManualUpdateUrl.Should().BeNull();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        result.ErrorMessage.Should().NotContain("Network is unreachable", "технический текст исключения кассиру не показываем");
        result.ErrorMessage.Should().NotContain("установленной копии").And.NotContain("установщик");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]       // лимит GitHub без токена
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Check_GitHubErrors_AreACalmLine(HttpStatusCode status)
    {
        var handler = new Handler(_ => new HttpResponseMessage(status));
        var result = await ManualUpdateCheck.CheckAsync(LinuxManifest, new Version(1, 17, 98, 0), default, Client(handler));
        result.IsUpdateAvailable.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Check_NoStableReleaseYet_404_IsNotAnError()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var result = await ManualUpdateCheck.CheckAsync(LinuxManifest, new Version(1, 17, 98, 0), default, Client(handler));
        result.IsUpdateAvailable.Should().BeFalse();
        result.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task Check_BrokenJson_IsACalmLine()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>not json</html>") });
        var result = await ManualUpdateCheck.CheckAsync(LinuxManifest, new Version(1, 17, 98, 0), default, Client(handler));
        result.IsUpdateAvailable.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Check_NoManifestAddress_IsNotConfigured_AndDoesNotCallTheNetwork()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var result = await ManualUpdateCheck.CheckAsync("", new Version(1, 17, 98, 0), default, Client(handler));
        result.IsConfigured.Should().BeFalse();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ErrorLine_IsFilledIn_ForAllFiveLanguages()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            var seen = new HashSet<string>();
            foreach (var language in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = language;
                var handler = new Handler(_ => throw new HttpRequestException("x"));
                var result = await ManualUpdateCheck.CheckAsync(LinuxManifest, new Version(1, 0), default, Client(handler));
                result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
                seen.Add(result.ErrorMessage!).Should().BeTrue($"текст на {language} отличается от остальных");
            }
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }
}
