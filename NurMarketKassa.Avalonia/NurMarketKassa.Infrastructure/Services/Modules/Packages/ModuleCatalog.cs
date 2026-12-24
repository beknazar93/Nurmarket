using System.Text.Json;

namespace NurMarketKassa.Services.Packages;

/// <summary>2026-12-23 (ТЗ «Докачка модулей», раздел 4.2; ответы Умара 21.12, п. 1–9): запись каталога пакетов модулей
/// <c>GET api/main/marketplace/modules/catalog/</c>. Источник права на модуль — только users/company/modules/; <c>entitled</c> здесь — подсказка.
/// Пакет проверяется своей подписью (manifest.sig внутри zip), поэтому каталогу сервера подпись не нужна; запасной каталог (GitHub) — подписан целиком.</summary>
public sealed record ModuleCatalogEntry
{
    public required string Module { get; init; }
    public required string PackageId { get; init; }
    public required string Version { get; init; }
    public string Kind { get; init; } = "content";
    public int EngineLevel { get; init; } = 1;
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public string? MinAppVersion { get; init; }
    public string? MaxAppVersion { get; init; }
    public long Size { get; init; }
    public required string Sha256 { get; init; }
    public required string Url { get; init; }
    public bool Revoked { get; init; }
    public bool Rollback { get; init; }
    public bool? Entitled { get; init; }
    /// <summary>Пакет платного модуля: качается только при включённом модуле (users/company/modules/). Поля нет — считаем платным (без права не качаем).</summary>
    public bool Paid { get; init; } = true;

    public Version ParsedVersion => ModulePackageFormat.ParseVersion(Version)!;

    public bool SupportsPlatform(string platform) => Platforms.Count == 0 || Platforms.Contains(platform, StringComparer.OrdinalIgnoreCase);

    public static ModuleCatalogEntry? Parse(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            return null;
        var module = ModuleManifest.Str(el, "module");
        if (!ModulePackageFormat.IsValidModuleCode(module))
            return null;
        var packageId = ModuleManifest.Str(el, "package_id") ?? module!;
        var version = ModuleManifest.Str(el, "version");
        var sha = ModuleManifest.Str(el, "sha256")?.ToLowerInvariant();
        var url = ModuleManifest.Str(el, "url") ?? ModuleManifest.Str(el, "package_url");
        var size = el.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
        // sha256 и размер обязательны (ТЗ 3.2): без них подмену не отличить от порчи.
        if (!ModulePackageFormat.IsValidPackageId(packageId, module!) || ModulePackageFormat.ParseVersion(version) is null
            || sha is null || sha.Length != 64 || !sha.All(Uri.IsHexDigit) || size <= 0 || size > ModulePackageFormat.MaxPackageBytes || string.IsNullOrWhiteSpace(url))
            return null;
        var platforms = new List<string>();
        if (el.TryGetProperty("platforms", out var p) && p.ValueKind == JsonValueKind.Array)
            foreach (var x in p.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } ps)
                    platforms.Add(ps.ToLowerInvariant());
        return new ModuleCatalogEntry
        {
            Module = module!, PackageId = packageId, Version = version!, Kind = (ModuleManifest.Str(el, "kind") ?? "content").ToLowerInvariant(),
            EngineLevel = ModuleManifest.Int(el, "engine_level") ?? 1, Platforms = platforms,
            MinAppVersion = ModuleManifest.Str(el, "min_app_version"), MaxAppVersion = ModuleManifest.Str(el, "max_app_version"),
            Size = size, Sha256 = sha, Url = url!.Trim(),
            Revoked = Bool(el, "revoked") ?? false, Rollback = Bool(el, "rollback") ?? false, Entitled = Bool(el, "entitled"), Paid = Bool(el, "paid") ?? true,
        };
    }

    /// <summary>Список записей из ответа: массив, {packages:[…]}, {results:[…]} или {items:[…]}. Не больше 500.</summary>
    public static List<ModuleCatalogEntry> ParseList(JsonElement root)
    {
        var arr = root;
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var name in new[] { "packages", "results", "items" })
                if (root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array)
                {
                    arr = a;
                    break;
                }
        var list = new List<ModuleCatalogEntry>();
        if (arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var el in arr.EnumerateArray())
        {
            if (list.Count >= 500)
                break;
            if (Parse(el) is { } e)
                list.Add(e);
        }
        return list;
    }

    private static bool? Bool(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
}

/// <summary>Что делать с одним пакетом после сверки каталога с установленным.</summary>
public enum ModulePlanAction { None, Download, Revoke, NeedsNewerApp, NoRight }

public sealed record ModulePlanItem(string PackageId, string Module, ModulePlanAction Action, ModuleCatalogEntry? Entry = null, string? RevokeVersion = null);

/// <summary>2026-12-23: чистая логика сверки (для тестов): отзыв, обновление, откат только с пометкой rollback, «Нужна новая версия кассы», право на платный пакет.</summary>
public static class ModuleCatalogPlanner
{
    public static List<ModulePlanItem> Plan(IReadOnlyList<ModuleCatalogEntry> catalog, IReadOnlyList<InstalledModulePackage> installed,
        Version app, string platform, Func<string, bool> moduleIsOn)
    {
        var result = new List<ModulePlanItem>();
        var byId = installed.ToDictionary(p => p.PackageId, StringComparer.Ordinal);
        foreach (var group in catalog.GroupBy(e => e.PackageId, StringComparer.Ordinal))
        {
            byId.TryGetValue(group.Key, out var have);
            var module = group.First().Module;

            // 1) Отзыв: установленная (текущая или прошлая) версия помечена revoked.
            if (have is not null)
                foreach (var r in group.Where(e => e.Revoked))
                    if (r.Version == have.Current || r.Version == have.Previous)
                        result.Add(new(group.Key, module, ModulePlanAction.Revoke, r, r.Version));

            var usable = group.Where(e => !e.Revoked && e.SupportsPlatform(platform) && Array.IndexOf(ModulePackageFormat.DataKinds, e.Kind) >= 0).ToList();
            var fits = usable.Where(e => !ModulePackageFormat.NeedsNewerApp(e.MinAppVersion, e.EngineLevel, app) && ModulePackageFormat.AppVersionFits(e.MinAppVersion, e.MaxAppVersion, app))
                .OrderByDescending(e => e.ParsedVersion).ToList();
            var haveVersion = have is not null && have.State != ModuleInstallState.Revoked ? ModulePackageFormat.ParseVersion(have.Current) : null;

            // Откат: каталог явно разрешил (rollback) версию ниже установленной — ставим её. Иначе — самая новая подходящая.
            var target = fits.FirstOrDefault(e => e.Rollback && haveVersion is not null && e.ParsedVersion < haveVersion) ?? fits.FirstOrDefault();
            var newerNeedsApp = usable.Where(e => ModulePackageFormat.NeedsNewerApp(e.MinAppVersion, e.EngineLevel, app))
                .Any(e => (target is null || e.ParsedVersion > target.ParsedVersion) && (haveVersion is null || e.ParsedVersion > haveVersion));

            if (target is not null)
            {
                var same = haveVersion is not null && target.ParsedVersion == haveVersion;
                var older = haveVersion is not null && target.ParsedVersion < haveVersion && !target.Rollback;
                // Тот же пакет повторно не качаем (тот же sha256); в карантине та же версия не ставится заново.
                if (!same && !older)
                {
                    if (target.Paid && !moduleIsOn(module))
                        result.Add(new(group.Key, module, ModulePlanAction.NoRight, target));
                    else
                        result.Add(new(group.Key, module, ModulePlanAction.Download, target));
                    continue;
                }
            }
            if (newerNeedsApp)
                result.Add(new(group.Key, module, ModulePlanAction.NeedsNewerApp, usable.OrderByDescending(e => e.ParsedVersion).First()));
        }
        return result;
    }
}
