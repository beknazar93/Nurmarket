using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NurMarketKassa.Services.Packages;

/// <summary>Кадр «Как это работает» из пакета: имя файла без языка и расширения (step-1 → step-1.webp / step-1.ky.webp) и подпись.</summary>
public sealed record ModuleCardStep(string FileStem, ModuleText Caption);

/// <summary>2026-12-23 (ТЗ «Докачка модулей», этап 1): контент карточки Маркетплейса из пакета — тексты на 5 языках, значок, цвет, «как пользоваться», «для кого»,
/// требования, кадры демо. Формат card.json — «nurcrm.module-card/1» (как в примере «Мясного отдела» 21.12). Только данные: строки и картинки, никаких формул и скриптов.
/// Все прочитанные файлы сверяются с подписанным манифестом (sha256).</summary>
public sealed class ModuleCard
{
    public required string Module { get; init; }
    public required string Version { get; init; }
    public required string Dir { get; init; }
    public required ModuleManifest Manifest { get; init; }
    public required ModuleText Title { get; init; }
    public required ModuleText Description { get; init; }
    public ModuleText? Tagline { get; init; }
    public ModuleText? ShortLine { get; init; }
    public IReadOnlyList<ModuleText> HowTo { get; init; } = [];
    public IReadOnlyList<ModuleText> ForWhom { get; init; } = [];
    public IReadOnlyList<ModuleText> Requirements { get; init; } = [];
    public IReadOnlyList<ModuleText> Features { get; init; } = [];
    public ModuleText? Note { get; init; }
    public string? Color { get; init; }
    /// <summary>Ключ встроенного значка (MarketplaceIcons), если пакет его указал и он есть в программе.</summary>
    public string? IconKey { get; init; }
    /// <summary>Геометрия значка 24×24 (path-data из icon.svg пакета); null — не SVG или разобрать не удалось.</summary>
    public string? IconPathData { get; init; }
    public IReadOnlyList<ModuleCardStep> Steps { get; init; } = [];

    /// <summary>Файл медиа пакета (байты сверены с манифестом); нет или не сошлось — null.</summary>
    public byte[]? ReadMedia(string relativePath)
    {
        try { return ModulePackageVerifier.ReadVerified(Dir, Manifest, relativePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Есть ли в пакете файл (по манифесту).</summary>
    public bool HasFile(string relativePath) => Manifest.Files.Any(f => string.Equals(f.Path, relativePath, StringComparison.OrdinalIgnoreCase));

    private static readonly Regex ColorRx = new("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant);
    private static readonly Regex SvgPathRx = new("<path\\b[^>]*?\\sd\\s*=\\s*\"([^\"]{1,8000})\"", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex PathDataRx = new("^[MmLlHhVvCcSsQqTtAaZz0-9.,\\s\\-+eE]+$", RegexOptions.CultureInvariant);

    /// <summary>Собрать карточку из установленной папки. Пакет без card.json — карточка из манифеста (название, описание, значок).
    /// Битый card.json или хэш — исключение (вызывающий отправляет пакет в карантин).</summary>
    public static ModuleCard Load(string dir, ModuleManifest manifest)
    {
        string? iconPath = null;
        if (manifest.Icon.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var svg = ModulePackageVerifier.ReadVerified(dir, manifest, manifest.Icon) ?? throw new InvalidDataException("значок не совпал с манифестом");
            iconPath = SvgToPathData(Encoding.UTF8.GetString(svg));
        }

        var cardFile = manifest.Files.FirstOrDefault(f => string.Equals(f.Path, "card.json", StringComparison.OrdinalIgnoreCase));
        if (cardFile is null)
            return new ModuleCard { Module = manifest.Module, Version = manifest.Version, Dir = dir, Manifest = manifest, Title = manifest.Title, Description = manifest.Description, IconPathData = iconPath };

        var bytes = ModulePackageVerifier.ReadVerified(dir, manifest, cardFile.Path) ?? throw new InvalidDataException("card.json не совпал с манифестом");
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("card.json не объект");
        var cardModule = ModuleManifest.Str(r, "module");
        if (cardModule is not null && cardModule != manifest.Module)
            throw new InvalidDataException("card.json от другого модуля");

        var steps = new List<ModuleCardStep>();
        if (r.TryGetProperty("steps", out var st) && st.ValueKind == JsonValueKind.Array)
            foreach (var el in st.EnumerateArray())
            {
                if (steps.Count >= 8)
                    break;
                var stem = el.ValueKind == JsonValueKind.Object ? ModuleManifest.Str(el, "image") : null;
                var caption = el.ValueKind == JsonValueKind.Object && el.TryGetProperty("caption", out var c) ? ModuleText.Parse(c, 300) : null;
                // Имя кадра — без расширения и папок, сам файл ищется как media/<имя>[.язык].webp|png и должен быть в манифесте.
                if (stem is not null && caption is not null && Regex.IsMatch(stem, "^[a-z0-9_-]{1,40}$"))
                    steps.Add(new ModuleCardStep(stem, caption));
            }

        var iconKey = ModuleManifest.Str(r, "icon_key");
        var color = ModuleManifest.Str(r, "color");
        return new ModuleCard
        {
            Module = manifest.Module, Version = manifest.Version, Dir = dir, Manifest = manifest,
            Title = Text(r, "title", 200) ?? manifest.Title,
            Description = Text(r, "description") ?? manifest.Description,
            Tagline = Text(r, "tagline", 400),
            ShortLine = Text(r, "short_line", 400),
            HowTo = List(r, "how_to_use"),
            ForWhom = List(r, "for_whom"),
            Requirements = List(r, "requirements"),
            Features = List(r, "features"),
            Note = Text(r, "note", 1000),
            Color = color is not null && ColorRx.IsMatch(color) ? color : null,
            IconKey = iconKey is not null && Regex.IsMatch(iconKey, "^[a-z0-9-]{1,60}$") ? iconKey : null,
            IconPathData = iconPath,
            Steps = steps,
        };
    }

    /// <summary>path-data всех &lt;path d="…"&gt; из SVG (поле 24×24); только команды и числа, иначе null.</summary>
    public static string? SvgToPathData(string svg)
    {
        if (svg.Length > 64 * 1024)
            return null;
        var parts = SvgPathRx.Matches(svg).Select(m => m.Groups[1].Value.Trim()).Where(d => d.Length > 0).ToList();
        if (parts.Count == 0)
            return null;
        var data = string.Join(" ", parts);
        return data.Length <= 16000 && PathDataRx.IsMatch(data) ? data : null;
    }

    private static ModuleText? Text(JsonElement r, string name, int max = 4000)
    {
        if (!r.TryGetProperty(name, out var v))
            return null;
        var t = ModuleText.Parse(v, max);
        return t is not null && t.IsComplete ? t : null; // текст не на всех 5 языках — не берём (останется встроенный)
    }

    private static IReadOnlyList<ModuleText> List(JsonElement r, string name)
    {
        if (!r.TryGetProperty(name, out var v))
            return [];
        if (v.ValueKind == JsonValueKind.Object)
            return ModuleText.Parse(v, 1000) is { IsComplete: true } one ? [one] : [];
        if (v.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<ModuleText>();
        foreach (var el in v.EnumerateArray())
            if (list.Count < 12 && ModuleText.Parse(el, 1000) is { IsComplete: true } t)
                list.Add(t);
        return list;
    }
}
