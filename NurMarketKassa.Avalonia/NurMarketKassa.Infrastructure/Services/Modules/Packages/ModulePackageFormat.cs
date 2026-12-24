using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NurMarketKassa.Services.Packages;

// 2026-12-23 (ТЗ «Докачка модулей Маркетплейса», этап 0; решение владельца: 1.18.15 — последнее обновление с новыми функциями, дальше новое приходит модулями):
// формат пакета модуля. Пакет — zip: manifest.json (что за модуль, версия, совместимость, ВСЕ файлы с sha256 и размером, значок и описание на 5 языках)
// + manifest.sig (ECDSA P-256 / SHA-256 над байтами manifest.json, DER в base64) + файлы данных. Кода в пакете нет: только данные из белого списка расширений.

/// <summary>Пределы и константы формата пакета.</summary>
public static class ModulePackageFormat
{
    /// <summary>Версия «движка данных» этой кассы. Пакет с engine_level выше — «Нужна новая версия кассы».</summary>
    public const int EngineLevel = 1;

    public const int SchemaVersion = 1;

    /// <summary>Предел размера zip (ответ Умара 21.12, п. 2).</summary>
    public const long MaxPackageBytes = 20L * 1024 * 1024;

    /// <summary>Предел распакованного размера всех файлов (защита от zip-бомбы).</summary>
    public const long MaxUnpackedBytes = 64L * 1024 * 1024;

    /// <summary>Предел одного файла после распаковки.</summary>
    public const long MaxFileBytes = 32L * 1024 * 1024;

    /// <summary>Предел числа файлов в пакете.</summary>
    public const int MaxFiles = 512;

    /// <summary>Сжатие сильнее — подозрение на zip-бомбу (для файлов больше 1 МБ).</summary>
    public const int MaxCompressionRatio = 100;

    public const long MaxManifestBytes = 256 * 1024;
    public const long MaxSignatureBytes = 4 * 1024;

    public const string ManifestName = "manifest.json";
    public const string SignatureName = "manifest.sig";

    /// <summary>Языки, обязательные для текстов пакета.</summary>
    public static readonly string[] Languages = ["ru", "ky", "en", "tr", "uz"];

    /// <summary>Виды пакетов, которые этот движок понимает (только данные). «code» — этап 4, сейчас не ставится.</summary>
    public static readonly string[] DataKinds = ["content", "data", "rules", "report", "print"];

    /// <summary>Разрешённые расширения файлов: только данные, ничего исполняемого.</summary>
    public static readonly string[] AllowedExtensions = [".json", ".svg", ".png", ".webp", ".gif", ".jpg", ".jpeg", ".txt", ".md"];

    /// <summary>Платформа этой кассы в терминах поля platforms.</summary>
    public static string CurrentPlatform => OperatingSystem.IsAndroid() ? "android" : OperatingSystem.IsLinux() ? "linux" : "win";

    private static readonly Regex ModuleCodeRx = new("^[a-z0-9_]{2,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex PackageIdRx = new("^[a-z0-9_]{2,64}(\\.[a-z0-9_]{1,32})?$", RegexOptions.CultureInvariant);

    public static bool IsValidModuleCode(string? code) => !string.IsNullOrEmpty(code) && ModuleCodeRx.IsMatch(code);

    public static bool IsValidPackageId(string? id, string module) =>
        !string.IsNullOrEmpty(id) && PackageIdRx.IsMatch(id) && (id == module || id.StartsWith(module + ".", StringComparison.Ordinal));

    /// <summary>Версия модуля: ровно «a.b.c» (числа). null — не версия.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var parts = text.Trim().Split('.');
        if (parts.Length != 3)
            return null;
        var n = new int[3];
        for (var i = 0; i < 3; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i]) || n[i] > 99999)
                return null;
        return new Version(n[0], n[1], n[2]);
    }

    /// <summary>Безопасное относительное имя файла пакета: только «/», без «..», «.», пустых частей, двоеточий, обратной черты, абсолютных путей и управляющих символов;
    /// расширение — из белого списка.</summary>
    public static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 200)
            return false;
        if (path[0] == '/' || path.Contains('\\') || path.Contains(':') || path.EndsWith('/'))
            return false;
        foreach (var ch in path)
            if (char.IsControl(ch) || ch is '*' or '?' or '"' or '<' or '>' or '|')
                return false;
        var segments = path.Split('/');
        if (segments.Length > 4)
            return false;
        foreach (var s in segments)
            if (s.Length == 0 || s == "." || s == ".." || s.Trim() != s || s.EndsWith('.') || IsWindowsDeviceName(s))
                return false;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return Array.IndexOf(AllowedExtensions, ext) >= 0;
    }

    // 2026-12-23 (аудит №7, М-3): имена устройств Windows (con, nul, aux, prn, com0-9, lpt0-9, conin$, conout$, в т. ч. «con.json», «nul.tar.png», «COM¹») —
    // такой файл не создать на Windows (установка своего же пакета падала бы). Сравнивается часть имени до первой точки, без пробелов, без учёта регистра.
    private static readonly HashSet<string> WindowsDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul", "conin$", "conout$",
        "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9", "com\u00b9", "com\u00b2", "com\u00b3",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9", "lpt\u00b9", "lpt\u00b2", "lpt\u00b3",
    };

    internal static bool IsWindowsDeviceName(string segment)
    {
        var dot = segment.IndexOf('.');
        var stem = (dot < 0 ? segment : segment[..dot]).TrimEnd(' ');
        return WindowsDeviceNames.Contains(stem);
    }

    /// <summary>Версия кассы подходит под min/max пакета (сравниваются три числа). Пусто — без ограничения.</summary>
    public static bool AppVersionFits(string? min, string? max, Version app)
    {
        var a = new Version(app.Major, app.Minor, Math.Max(app.Build, 0));
        if (ParseVersion(min) is { } lo && a < lo)
            return false;
        if (ParseVersion(max) is { } hi && a > hi)
            return false;
        return true;
    }

    /// <summary>Касса слишком старая для пакета: min_app_version выше или engine_level выше нашего.</summary>
    public static bool NeedsNewerApp(string? min, int engineLevel, Version app) =>
        engineLevel > EngineLevel || (ParseVersion(min) is { } lo && new Version(app.Major, app.Minor, Math.Max(app.Build, 0)) < lo);

    /// <summary>Код языка программы (ru, ky, en, tr, uz).</summary>
    public static string CurrentLanguage => Tr.T("ru", "ky", "en", "tr", "uz");
}

/// <summary>Текст на 5 языках. Pick — язык программы, иначе русский.</summary>
public sealed class ModuleText
{
    public IReadOnlyDictionary<string, string> Values { get; }

    public ModuleText(IReadOnlyDictionary<string, string> values) => Values = values;

    public bool IsComplete => ModulePackageFormat.Languages.All(l => Values.TryGetValue(l, out var v) && !string.IsNullOrWhiteSpace(v));

    public string Pick(string? language = null)
    {
        var lang = language ?? ModulePackageFormat.CurrentLanguage;
        if (Values.TryGetValue(lang, out var v) && !string.IsNullOrWhiteSpace(v))
            return v;
        return Values.TryGetValue("ru", out var ru) ? ru : "";
    }

    /// <summary>Объект {ru, ky, en, tr, uz}; другой вид — null. Длинные строки обрезаются (защита витрины).</summary>
    public static ModuleText? Parse(JsonElement el, int maxLength = 4000)
    {
        if (el.ValueKind != JsonValueKind.Object)
            return null;
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var lang in ModulePackageFormat.Languages)
            if (el.TryGetProperty(lang, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s)
                d[lang] = s.Length > maxLength ? s[..maxLength] : s;
        return d.Count == 0 ? null : new ModuleText(d);
    }
}

/// <summary>Файл пакета из манифеста.</summary>
public sealed record ModuleManifestFile(string Path, long Size, string Sha256);

/// <summary>manifest.json пакета (разбирается ТОЛЬКО после проверки подписи).</summary>
public sealed class ModuleManifest
{
    public required string Module { get; init; }
    public required string PackageId { get; init; }
    public required string Version { get; init; }
    public required string Kind { get; init; }
    public int EngineLevel { get; init; }
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public string? MinAppVersion { get; init; }
    public string? MaxAppVersion { get; init; }
    public string Icon { get; init; } = "";
    public required ModuleText Title { get; init; }
    public required ModuleText Description { get; init; }
    public IReadOnlyList<ModuleManifestFile> Files { get; init; } = [];

    public Version ParsedVersion => ModulePackageFormat.ParseVersion(Version)!;

    public bool SupportsPlatform(string platform) => Platforms.Count == 0 || Platforms.Contains(platform, StringComparer.OrdinalIgnoreCase);

    /// <summary>Разбор и строгая проверка полей. Ошибка — текст причины в <paramref name="error"/>.</summary>
    public static ModuleManifest? Parse(byte[] json, out string error)
    {
        error = "";
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object)
                return Fail("корень не объект", out error);
            if (Int(r, "schema_version") != ModulePackageFormat.SchemaVersion)
                return Fail("schema_version", out error);
            var module = Str(r, "module");
            if (!ModulePackageFormat.IsValidModuleCode(module))
                return Fail("module", out error);
            var packageId = Str(r, "package_id") ?? module!;
            if (!ModulePackageFormat.IsValidPackageId(packageId, module!))
                return Fail("package_id", out error);
            var version = Str(r, "version");
            if (ModulePackageFormat.ParseVersion(version) is null)
                return Fail("version", out error);
            var kind = Str(r, "kind")?.ToLowerInvariant();
            if (string.IsNullOrEmpty(kind))
                return Fail("kind", out error);
            var engine = Int(r, "engine_level");
            if (engine is null or < 1)
                return Fail("engine_level", out error);
            var min = Str(r, "min_app_version");
            if (ModulePackageFormat.ParseVersion(min) is null)
                return Fail("min_app_version", out error);
            var max = Str(r, "max_app_version");
            if (!string.IsNullOrEmpty(max) && ModulePackageFormat.ParseVersion(max) is null)
                return Fail("max_app_version", out error);
            var platforms = new List<string>();
            if (r.TryGetProperty("platforms", out var p) && p.ValueKind == JsonValueKind.Array)
                foreach (var x in p.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } s)
                        platforms.Add(s.ToLowerInvariant());
            if (platforms.Count == 0)
                return Fail("platforms", out error);
            var title = r.TryGetProperty("title", out var t) ? ModuleText.Parse(t, 200) : null;
            if (title is null || !title.IsComplete)
                return Fail("title на 5 языках", out error);
            var description = r.TryGetProperty("description", out var d) ? ModuleText.Parse(d) : null;
            if (description is null || !description.IsComplete)
                return Fail("description на 5 языках", out error);
            var icon = Str(r, "icon");
            if (!ModulePackageFormat.IsSafeRelativePath(icon) || !(icon!.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
                return Fail("icon", out error);
            if (!r.TryGetProperty("files", out var f) || f.ValueKind != JsonValueKind.Array)
                return Fail("files", out error);
            var files = new List<ModuleManifestFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in f.EnumerateArray())
            {
                if (files.Count >= ModulePackageFormat.MaxFiles)
                    return Fail("слишком много файлов", out error);
                var path = el.ValueKind == JsonValueKind.Object ? Str(el, "path") : null;
                var sha = el.ValueKind == JsonValueKind.Object ? Str(el, "sha256")?.ToLowerInvariant() : null;
                var size = el.ValueKind == JsonValueKind.Object && el.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var n) ? n : -1;
                if (!ModulePackageFormat.IsSafeRelativePath(path) || path is ModulePackageFormat.ManifestName or ModulePackageFormat.SignatureName)
                    return Fail($"опасное имя файла «{path}»", out error);
                if (sha is null || sha.Length != 64 || !sha.All(Uri.IsHexDigit))
                    return Fail($"sha256 файла «{path}»", out error);
                if (size < 0 || size > ModulePackageFormat.MaxFileBytes)
                    return Fail($"размер файла «{path}»", out error);
                if (!seen.Add(path!))
                    return Fail($"повтор файла «{path}»", out error);
                files.Add(new ModuleManifestFile(path!, size, sha));
            }
            if (files.Sum(x => x.Size) > ModulePackageFormat.MaxUnpackedBytes)
                return Fail("распакованный размер больше предела", out error);
            if (!seen.Contains(icon))
                return Fail("файла значка нет в списке", out error);
            return new ModuleManifest
            {
                Module = module!, PackageId = packageId, Version = version!, Kind = kind, EngineLevel = engine.Value, Platforms = platforms,
                MinAppVersion = min, MaxAppVersion = string.IsNullOrEmpty(max) ? null : max, Icon = icon, Title = title, Description = description, Files = files,
            };
        }
        catch (JsonException ex)
        {
            error = "manifest.json не JSON (строка " + ex.LineNumber + ")";
            return null;
        }
    }

    private static ModuleManifest? Fail(string what, out string error)
    {
        error = "неверное поле манифеста: " + what;
        return null;
    }

    internal static string? Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;

    internal static int? Int(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
}
