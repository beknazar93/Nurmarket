using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Updates;

/// <summary>2026-12-17 («Ваша касса устарела», ответ Умара 17.12): разбор ответа client-versions в любой из форм, числовое сравнение версий, «пусто — плашки нет», скрытие на 24 ч.</summary>
[Collection("ClientVersionsStatic")]
public sealed class ClientVersionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-clientversions-" + Guid.NewGuid().ToString("N")[..8]);

    public ClientVersionsTests() => ClientVersions.ResetForTests(_dir);

    public void Dispose()
    {
        ClientVersions.ResetForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка теста */ }
    }

    private static string? Parse(string json, params string[] keys) =>
        ClientVersions.ParseLatest(JsonDocument.Parse(json).RootElement, keys.Length == 0 ? new[] { "kassa", "desktop" } : keys);

    [Theory]
    [InlineData("\"1.18.12\"", "1.18.12")]
    [InlineData("\"v1.18.12\"", "1.18.12")]
    [InlineData("{\"kassa\":\"1.18.12\",\"mobile\":\"1.18.35\"}", "1.18.12")]
    [InlineData("{\"desktop\":\"1.18.12\"}", "1.18.12")]
    [InlineData("{\"latest\":\"1.18.12\"}", "1.18.12")]
    [InlineData("{\"latest\":{\"kassa\":\"1.18.12\",\"mobile\":\"1.18.35\"}}", "1.18.12")]
    [InlineData("{\"client_versions\":{\"latest\":{\"desktop\":\"1.18.12\"}}}", "1.18.12")]
    [InlineData("{\"kassa\":{\"version\":\"1.18.12\",\"url\":\"https://nurcrm.kg\"}}", "1.18.12")]
    [InlineData("{\"kassa\":{\"latest\":\"1.18.12\"}}", "1.18.12")]
    [InlineData("[{\"app\":\"mobile\",\"version\":\"1.18.35\"},{\"app\":\"kassa\",\"version\":\"1.18.12\"}]", "1.18.12")]
    [InlineData("{\"KASSA\":\"1.18.12\"}", "1.18.12")]
    public void ParseLatest_KnownForms(string json, string expected) => Parse(json).Should().Be(expected);

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"latest\":null}")]
    [InlineData("{\"latest\":\"\"}")]
    [InlineData("{\"kassa\":\"\",\"desktop\":null}")]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"скоро\"")]
    [InlineData("[]")]
    [InlineData("{\"mobile\":\"1.18.35\"}")]   // мобилка — не наша программа
    [InlineData("{\"latest\":{\"mobile\":\"1.18.35\"}}")]
    [InlineData("{\"kassa\":{\"x\":1}}")]
    public void ParseLatest_EmptyOrForeign_Null(string json) => Parse(json).Should().BeNull();

    [Fact]
    public void ParseLatest_OwnerKeyWinsForOwnerProgram()
    {
        Parse("{\"owner\":\"1.18.20\",\"kassa\":\"1.18.12\"}", "owner", "kassa").Should().Be("1.18.20");
        Parse("{\"kassa\":\"1.18.12\"}", "owner", "kassa").Should().Be("1.18.12", "нет ключа owner — берём общий");
    }

    [Theory]
    [InlineData("1.18.12", "1.18.9", true)]    // числовое, не строковое: 12 > 9
    [InlineData("1.18.9", "1.18.12", false)]
    [InlineData("1.18.12", "1.18.12", false)]
    [InlineData("1.19", "1.18.12", true)]
    [InlineData("2.0.0", "1.99.99", true)]
    [InlineData("1.18", "1.18.0", false)]
    [InlineData("v1.18.13", "1.18.12", true)]
    [InlineData("1.18.12-beta", "1.18.12", false)]
    [InlineData("1.18.13+abc", "1.18.12", true)]
    [InlineData("1.18.12", "1.18.12.5", false)]
    [InlineData("мусор", "1.18.12", false)]
    [InlineData("", "1.18.12", false)]
    [InlineData(null, "1.18.12", false)]
    [InlineData("1.18.12", null, false)]
    [InlineData("1.18.x", "1.18.12", false)]
    public void IsNewer_Numeric(string? latest, string? current, bool expected) => ClientVersions.IsNewer(latest, current).Should().Be(expected);

    [Fact]
    public void NothingFromServer_NoBanner()
    {
        ClientVersions.CurrentVersion = () => "1.18.11";
        ClientVersions.VersionToShow().Should().BeNull("сервер пока ничего не прислал");
        ClientVersions.SetForTests(null);
        ClientVersions.VersionToShow().Should().BeNull();
    }

    [Fact]
    public void NewerShown_SameOrOlderNot()
    {
        ClientVersions.CurrentVersion = () => "1.18.11";
        ClientVersions.SetForTests("1.18.12");
        ClientVersions.VersionToShow().Should().Be("1.18.12");
        ClientVersions.SetForTests("1.18.11");
        ClientVersions.VersionToShow().Should().BeNull("версия та же");
        ClientVersions.SetForTests("1.18.9");
        ClientVersions.VersionToShow().Should().BeNull("сервер отстаёт — не пугаем");
    }

    [Fact]
    public void Dismiss_HidesFor24Hours_ThenReturns_AndSurvivesRestart()
    {
        var now = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);
        ClientVersions.UtcNow = () => now;
        ClientVersions.CurrentVersion = () => "1.18.11";
        ClientVersions.SetForTests("1.18.12");
        ClientVersions.VersionToShow().Should().Be("1.18.12");

        var changed = 0;
        void OnChanged() => changed++;
        ClientVersions.Changed += OnChanged;
        try { ClientVersions.Dismiss(); }
        finally { ClientVersions.Changed -= OnChanged; }
        changed.Should().Be(1);
        ClientVersions.VersionToShow().Should().BeNull("«×» — скрыто");

        now = now.AddHours(23);
        ClientVersions.VersionToShow().Should().BeNull("ещё не прошли сутки");

        // «перезапуск»: память забыта, файл остался
        ClientVersions.ResetForTests(_dir);
        ClientVersions.UtcNow = () => now;
        ClientVersions.CurrentVersion = () => "1.18.11";
        ClientVersions.SetForTests("1.18.12");
        ClientVersions.VersionToShow().Should().BeNull("скрытие запомнено на диске");

        now = now.AddHours(2);
        ClientVersions.VersionToShow().Should().Be("1.18.12", "через 24 ч плашка возвращается");
    }

    [Fact]
    public void NoteCapabilities_ReadsBlock_AbsentBlockKeepsOldValue()
    {
        ClientVersions.CurrentVersion = () => "1.18.11";
        ClientVersions.NoteCapabilities(JsonDocument.Parse("{\"features\":[\"coupons\"],\"client_versions\":{\"latest\":{\"kassa\":\"1.18.12\"}}}").RootElement);
        ClientVersions.Latest.Should().Be("1.18.12");

        ClientVersions.NoteCapabilities(JsonDocument.Parse("{\"features\":[\"coupons\"]}").RootElement);
        ClientVersions.Latest.Should().Be("1.18.12", "блока нет (старый сервер) — прежнее значение не стирается");

        ClientVersions.NoteCapabilities(JsonDocument.Parse("{\"client_versions\":{\"latest\":null}}").RootElement);
        ClientVersions.Latest.Should().BeNull("сервер явно прислал пусто — плашки нет");
        ClientVersions.VersionToShow().Should().BeNull();
    }

    [Fact]
    public async Task Refresh_AfterFreshCapabilities_MakesNoRequest()
    {
        ClientVersions.NoteCapabilities(JsonDocument.Parse("{\"client_versions\":{\"latest\":\"1.18.12\"}}").RootElement);
        // api = null! не трогается: свежий ответ capabilities уже есть, отдельный запрос не нужен
        await ClientVersions.RefreshAsync(null!);
        ClientVersions.Latest.Should().Be("1.18.12");
    }
}
