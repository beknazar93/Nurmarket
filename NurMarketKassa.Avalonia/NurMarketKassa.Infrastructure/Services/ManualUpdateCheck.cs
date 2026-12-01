using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.Services;

/// <summary>2026-11-29 (жалоба владельца: на Linux-ноутбуке «Настройки → Обновления → Проверить обновления» писало «приложение запущено не из установленной копии…», «почему для Linux не идёт
/// обновление?»): у Linux-архива (tar.gz) и у запуска из папки без установщика Velopack работать не может — автообновления там нет. Но узнать, что вышла новая версия, можно:
/// спрашиваем публичный GitHub API (без токена) о последнем выпуске репозитория из <c>Updates.ManifestUrl</c> (Linux — Nurmarket-Linux, тег «linux-X.Y.Z»; Windows-переносимый — Nurmarket),
/// сравниваем тег с версией запущенной сборки и отдаём ссылку на страницу выпуска — обновление вручную. Автоустановки на Linux нет (отдельная задача).
/// Сеть не обязательна: любой сбой — спокойная строка, а не исключение.</summary>
public static class ManualUpdateCheck
{
    private static readonly HttpClient Http = ExternalHttp.Create(TimeSpan.FromSeconds(10), "NurMarketKassa-Kassa");

    /// <summary>Тег выпуска: необязательная приставка из букв и «-» («linux-», «win-»), необязательная «v», затем 2–4 числа через точку: «linux-1.17.99», «v1.17.99», «1.17.99».</summary>
    private static readonly Regex TagPattern = new(@"^\s*(?:[A-Za-z]+-)?[vV]?(?<version>\d+(?:\.\d+){1,3})\s*$", RegexOptions.Compiled);

    /// <summary>Версия из тега выпуска (приставка платформы и «v» отбрасываются).</summary>
    public static bool TryParseReleaseTag(string? tag, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(tag))
            return false;
        var match = TagPattern.Match(tag);
        return match.Success && Version.TryParse(match.Groups["version"].Value, out version!);
    }

    /// <summary>Сравнение без учёта хвоста «.0»: сборка 1.17.99.0 и тег 1.17.99 — одна версия.</summary>
    public static bool IsNewer(Version latest, Version running) =>
        Normalize(latest).CompareTo(Normalize(running)) > 0;

    private static Version Normalize(Version v) =>
        new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>Версия для показа кассиру: «1.17.99» (без хвоста «.0»).</summary>
    public static string Display(Version v) => v.Revision > 0 ? v.ToString(4) : v.Build >= 0 ? v.ToString(3) : v.ToString(2);

    /// <summary>Разбор ответа GitHub «последний выпуск» (releases/latest): тег и ссылка на страницу выпуска. Пусто/не тот JSON — «нет данных».</summary>
    public static AppUpdateCheckResult Parse(string json, Version? running)
    {
        var current = running is null ? null : Display(running);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        if (!TryParseReleaseTag(tag, out var latest))
            return new AppUpdateCheckResult(true, false, current, null, null); // выпуска с понятной версией нет — считаем, что новее нет
        var page = root.TryGetProperty("html_url", out var u) ? u.GetString() : null;
        var newer = running is not null && IsNewer(latest, running);
        return newer
            ? new AppUpdateCheckResult(true, true, current, Display(latest), null, null, ManualUpdateUrl: string.IsNullOrWhiteSpace(page) ? null : page)
            : new AppUpdateCheckResult(true, false, current, Display(latest), null);
    }

    /// <summary>Спрашивает GitHub о последнем выпуске. Нет адреса — «не настроено»; нет связи, лимит, не тот ответ — спокойная строка в <c>ErrorMessage</c> (без исключений).</summary>
    public static async Task<AppUpdateCheckResult> CheckAsync(string? manifestUrl, Version? running, CancellationToken cancellationToken = default, HttpClient? http = null)
    {
        var current = running is null ? null : Display(running);
        if (string.IsNullOrWhiteSpace(manifestUrl))
            return new AppUpdateCheckResult(false, false, current, null, null);
        try
        {
            using var response = await (http ?? Http).GetAsync(manifestUrl, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new AppUpdateCheckResult(true, false, current, null, null); // стабильного выпуска в репозитории ещё нет
            if (!response.IsSuccessStatusCode)
            {
                PosLogger.Log($"Проверка обновлений (вручную): GitHub ответил {(int)response.StatusCode}.", "WARNING");
                return new AppUpdateCheckResult(true, false, current, null, Unavailable());
            }
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return Parse(json, running);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            PosLogger.Log($"Проверка обновлений (вручную) не удалась: {ex.GetType().Name}: {ex.Message}", "WARNING");
            return new AppUpdateCheckResult(true, false, current, null, Unavailable());
        }
    }

    /// <summary>Спокойная причина без технических слов: нет связи с GitHub.</summary>
    private static string Unavailable() => Tr.T(
        "нет связи со страницей выпусков (GitHub). Проверьте интернет и повторите позже",
        "чыгарылыштар барагы (GitHub) менен байланыш жок. Интернетти текшерип, кийинчерээк кайталаңыз",
        "can't reach the releases page (GitHub). Check the internet and try again later",
        "sürüm sayfasına (GitHub) ulaşılamıyor. İnterneti kontrol edip daha sonra tekrar deneyin",
        "relizlar sahifasi (GitHub) bilan aloqa yo'q. Internetni tekshirib, keyinroq qayta urinib ko'ring");
}
