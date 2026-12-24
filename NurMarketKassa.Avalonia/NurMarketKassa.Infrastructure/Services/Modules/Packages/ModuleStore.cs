using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services.Packages;

public enum ModuleInstallState { Ok, Quarantine, Revoked }

/// <summary>Запись modules.json об одном пакете.</summary>
public sealed class InstalledModulePackage
{
    public string PackageId { get; set; } = "";
    public string Module { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Current { get; set; } = "";
    public string? Previous { get; set; }
    /// <summary>sha256 zip текущей версии (повторно не качаем тот же пакет).</summary>
    public string Sha256 { get; set; } = "";
    public ModuleInstallState State { get; set; } = ModuleInstallState.Ok;
    public string Reason { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; }
}

public enum ModuleInstallStatus { Installed, AlreadyInstalled, Rejected, Downgrade, NotForThisApp, Failed }

public sealed record ModuleInstallResult(ModuleInstallStatus Status, ModuleVerifyStatus Verify = ModuleVerifyStatus.Ok, string Error = "", ModuleManifest? Manifest = null);

/// <summary>2026-12-23 (ТЗ «Докачка модулей», разделы 3.3 и 4.4, этап 1): папки и установка пакетов модулей.
/// Всё лежит в <c>AppPaths.KassaLocal\Modules</c> (не в папке программы «current», которую заменяет Velopack; не рядом с pos_local.db и user-settings.json):
/// <c>Modules\&lt;код&gt;\&lt;версия&gt;\</c> — файлы (второй пакет того же модуля: <c>Modules\&lt;код&gt;\&lt;часть&gt;\&lt;версия&gt;\</c>), <c>Modules\modules.json</c> — что стоит,
/// <c>Modules\.staging\</c> — распаковка. Установка атомарная: проверка и распаковка в .staging → переименование папки → запись modules.json.
/// Хранится не больше 2 версий пакета (текущая и прошлая — для отката). Модуль не получает и не трогает ни токен, ни настройки, ни базу кассы.</summary>
public sealed class ModuleStore
{
    private readonly object _lock = new();
    private readonly Func<IReadOnlyList<byte[]>> _keys;
    private readonly Func<Version> _appVersion;
    private readonly Func<DateTime> _now;
    private Dictionary<string, InstalledModulePackage>? _packages;

    public ModuleStore(string root, Func<IReadOnlyList<byte[]>>? keys = null, Func<Version>? appVersion = null, Func<DateTime>? nowUtc = null)
    {
        Root = root;
        var baseKeys = keys ?? (() => ModuleSigningKeys.Trusted);
        // 2026-12-24 (аудит №8, п. 4): отозванные ключи (подписанный список отзыва из каталога, ModuleKeyTrust) пакеты не проверяют
        _keys = () => ModuleKeyTrust.ForRoot(root).Filter(baseKeys());
        _appVersion = appVersion ?? (() => AppVersionInfo.CurrentVersion);
        _now = nowUtc ?? (() => DateTime.UtcNow);
    }

    /// <summary>Папка модулей по умолчанию: %LOCALAPPDATA%\NurMarketKassa\Modules (через AppPaths — тесты и стенды уходят во временную папку).</summary>
    public static string DefaultRoot => Path.Combine(AppPaths.KassaLocal, "Modules");

    public string Root { get; }
    public string StagingRoot => Path.Combine(Root, ".staging");
    public string DownloadsRoot => Path.Combine(Root, ".downloads");
    private string IndexPath => Path.Combine(Root, "modules.json");

    /// <summary>Набор пакетов изменился (установка, откат, карантин, отзыв). Приходит из любого потока.</summary>
    public event Action? Changed;

    public string PackageDir(string module, string packageId, string version)
    {
        // 2026-12-24 (аудит кассы №9, М-1): «.data» ставился в ту же папку, что «.content» (Modules\код\версия) — пакеты одной версии стирали друг друга
        // (Directory.Delete при установке второго), и первый уходил в карантин. Теперь «.data» — своя папка Modules\код\data\версия, как прочие части.
        // Основная папка — у «код» и «код.content» (там уже стоят установленные пакеты; второй такой же пары InstallFromZip не допустит, см. SharesDirWithOther).
        var part = packageId == module || packageId == module + ".content" ? null : packageId[(module.Length + 1)..];
        return part is null ? Path.Combine(Root, module, version) : Path.Combine(Root, module, part, version);
    }

    /// <summary>2026-12-24 (аудит №9, М-1): другой установленный пакет, текущая или прошлая версия которого лежит в папке <paramref name="dir"/>; null — папка свободна.</summary>
    private string? SharesDirWithOther(Dictionary<string, InstalledModulePackage> all, string packageId, string dir)
    {
        foreach (var o in all.Values)
        {
            if (string.Equals(o.PackageId, packageId, StringComparison.Ordinal))
                continue;
            foreach (var v in new[] { o.Current, o.Previous })
                if (!string.IsNullOrEmpty(v) && string.Equals(Path.GetFullPath(PackageDir(o.Module, o.PackageId, v)), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                    return o.PackageId;
        }
        return null;
    }

    public IReadOnlyList<InstalledModulePackage> All
    {
        get
        {
            lock (_lock)
                return Load().Values.Select(Clone).ToList();
        }
    }

    public InstalledModulePackage? Find(string packageId)
    {
        lock (_lock)
            return Load().TryGetValue(packageId, out var p) ? Clone(p) : null;
    }

    // ───────────────────────────── установка ─────────────────────────────

    /// <param name="zipSha256">sha256 zip (из каталога или посчитанный) — пишется в modules.json.</param>
    /// <param name="allowRollback">Каталог разрешил откат на эту (более старую) версию (поле rollback).</param>
    public ModuleInstallResult InstallFromZip(string zipPath, string zipSha256, bool allowRollback = false, string? expectedModule = null, string? expectedVersion = null)
    {
        var staging = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N")[..12]);
        try
        {
            Directory.CreateDirectory(StagingRoot);
            var v = ModulePackageVerifier.VerifyFile(zipPath, _keys(), staging);
            if (!v.Ok || v.Manifest is null)
            {
                PosLogger.Log($"Модули: пакет отклонён ({v.Status}{(v.Error.Length > 0 ? ": " + v.Error : "")}) — удалён.", "WARNING");
                return new(ModuleInstallStatus.Rejected, v.Status, v.Error);
            }
            var m = v.Manifest;
            if (expectedModule is not null && !string.Equals(m.Module, expectedModule, StringComparison.Ordinal)
                || expectedVersion is not null && !string.Equals(m.Version, expectedVersion, StringComparison.Ordinal))
            {
                PosLogger.Log($"Модули: пакет «{m.PackageId}» {m.Version} не совпал с каталогом ({expectedModule} {expectedVersion}) — удалён.", "WARNING");
                return new(ModuleInstallStatus.Rejected, ModuleVerifyStatus.BadManifest, "не совпал с каталогом", m);
            }
            if (Array.IndexOf(ModulePackageFormat.DataKinds, m.Kind) < 0 || !m.SupportsPlatform(ModulePackageFormat.CurrentPlatform)
                || !ModulePackageFormat.AppVersionFits(m.MinAppVersion, m.MaxAppVersion, _appVersion()) || m.EngineLevel > ModulePackageFormat.EngineLevel)
            {
                PosLogger.Log($"Модули: пакет «{m.PackageId}» {m.Version} не для этой кассы (kind={m.Kind}, engine={m.EngineLevel}, min={m.MinAppVersion}) — не ставим.", "WARNING");
                return new(ModuleInstallStatus.NotForThisApp, Manifest: m);
            }

            lock (_lock)
            using (ProcessLock())
            {
                var all = Load();
                all.TryGetValue(m.PackageId, out var cur);
                if (cur is not null && ModulePackageFormat.ParseVersion(cur.Current) is { } have)
                {
                    if (have == m.ParsedVersion && cur.State == ModuleInstallState.Ok && Directory.Exists(PackageDir(m.Module, m.PackageId, cur.Current)))
                        return new(ModuleInstallStatus.AlreadyInstalled, Manifest: m);
                    if (m.ParsedVersion < have && !allowRollback)
                    {
                        PosLogger.Log($"Модули: «{m.PackageId}» {m.Version} старее установленной {cur.Current}, откат каталогом не разрешён — не ставим.", "WARNING");
                        return new(ModuleInstallStatus.Downgrade, Manifest: m);
                    }
                }

                var target = PackageDir(m.Module, m.PackageId, m.Version);
                // 2026-12-24 (аудит №9, М-1): папка занята другим пакетом этого модуля («код» и «код.content» одной версии) — не стираем чужие файлы, пакет не ставим.
                if (SharesDirWithOther(all, m.PackageId, target) is { } owner)
                {
                    PosLogger.Log($"Модули: «{m.PackageId}» {m.Version} — папка {target} занята пакетом «{owner}», не ставим.", "WARNING");
                    return new(ModuleInstallStatus.Rejected, ModuleVerifyStatus.BadManifest, "папка занята другим пакетом модуля", m);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (Directory.Exists(target))
                    Directory.Delete(target, true);
                Directory.Move(staging, target);

                var entry = cur ?? new InstalledModulePackage { PackageId = m.PackageId, Module = m.Module };
                var oldCurrent = cur?.Current;
                entry.Module = m.Module;
                entry.Kind = m.Kind;
                if (oldCurrent is not null && oldCurrent != m.Version && cur!.State == ModuleInstallState.Ok)
                    entry.Previous = oldCurrent;
                else if (entry.Previous == m.Version)
                    entry.Previous = null;
                entry.Current = m.Version;
                entry.Sha256 = zipSha256.ToLowerInvariant();
                entry.State = ModuleInstallState.Ok;
                entry.Reason = "";
                entry.UpdatedAtUtc = _now();
                all[m.PackageId] = entry;
                Save(all);
                PruneVersions(entry);
            }
            PosLogger.Log($"Модули: установлен пакет «{m.PackageId}» {m.Version}.", "INFO");
            RaiseChanged();
            return new(ModuleInstallStatus.Installed, Manifest: m);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Модули: установка пакета не удалась ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return new(ModuleInstallStatus.Failed, Error: ex.Message);
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    /// <summary>Откат на прошлую версию; прошлой нет — пакет выключается (state) и встроенный контент снова главный.</summary>
    public bool Rollback(string packageId, string reason)
    {
        lock (_lock)
        using (ProcessLock())
        {
            var all = Load();
            if (!all.TryGetValue(packageId, out var e))
                return false;
            var bad = e.Current;
            if (e.Previous is { } prev && Directory.Exists(PackageDir(e.Module, e.PackageId, prev)))
            {
                e.Current = prev;
                e.Previous = null;
                e.Sha256 = "";
                e.State = ModuleInstallState.Ok;
                e.Reason = "";
                TryDeleteDir(PackageDir(e.Module, e.PackageId, bad));
                PosLogger.Log($"Модули: «{packageId}» откат {bad} → {prev} ({reason}).", "WARNING");
            }
            else
            {
                e.State = ModuleInstallState.Quarantine;
                e.Reason = reason;
                PosLogger.Log($"Модули: «{packageId}» {bad} выключен ({reason}), прошлой версии нет — работает встроенное.", "WARNING");
            }
            e.UpdatedAtUtc = _now();
            Save(all);
        }
        RaiseChanged();
        return true;
    }

    /// <summary>Карантин: пакет сломан при загрузке. Откат на прошлую версию, иначе выключение (ТЗ 3.3).</summary>
    public void Quarantine(string packageId, string reason)
    {
        PosLogger.Log($"Модули: «{packageId}» в карантине: {reason}", "WARNING");
        Rollback(packageId, "карантин: " + reason);
    }

    /// <summary>Каталог пометил версию revoked: текущая — откат или выключение; прошлая — удаляется.</summary>
    public void Revoke(string packageId, string version)
    {
        bool changed = false;
        lock (_lock)
        using (ProcessLock())
        {
            var all = Load();
            if (!all.TryGetValue(packageId, out var e))
                return;
            if (e.Previous == version)
            {
                TryDeleteDir(PackageDir(e.Module, e.PackageId, version));
                e.Previous = null;
                e.UpdatedAtUtc = _now();
                Save(all);
                changed = true;
            }
            else if (e.Current == version && e.State != ModuleInstallState.Revoked)
            {
                if (e.Previous is { } prev && Directory.Exists(PackageDir(e.Module, e.PackageId, prev)))
                {
                    TryDeleteDir(PackageDir(e.Module, e.PackageId, version));
                    e.Current = prev;
                    e.Previous = null;
                    e.Sha256 = "";
                    e.State = ModuleInstallState.Ok;
                }
                else
                {
                    e.State = ModuleInstallState.Revoked;
                    e.Reason = "revoked";
                }
                e.UpdatedAtUtc = _now();
                Save(all);
                changed = true;
                PosLogger.Log($"Модули: «{packageId}» {version} отозван каталогом — {(e.State == ModuleInstallState.Ok ? "откат на " + e.Current : "выключен")}.", "WARNING");
            }
        }
        if (changed)
            RaiseChanged();
    }

    /// <summary>Удалить пакет целиком (обе версии).</summary>
    public void Remove(string packageId)
    {
        lock (_lock)
        using (ProcessLock())
        {
            var all = Load();
            if (!all.Remove(packageId, out var e))
                return;
            TryDeleteDir(PackageDir(e.Module, e.PackageId, e.Current));
            if (e.Previous is { } p)
                TryDeleteDir(PackageDir(e.Module, e.PackageId, p));
            Save(all);
        }
        RaiseChanged();
    }

    /// <summary>Папка текущей рабочей версии; пакет выключен (карантин/отзыв) или нет — null.</summary>
    public string? ActiveDir(InstalledModulePackage p) =>
        p.State == ModuleInstallState.Ok && p.Current.Length > 0 ? PackageDir(p.Module, p.PackageId, p.Current) : null;

    /// <summary>Уборка: недокачанное и распаковка, брошенные при падении.</summary>
    public void CleanupLeftovers()
    {
        TryDeleteDir(StagingRoot);
    }

    // ───────────────────────────── служебное ─────────────────────────────

    private void PruneVersions(InstalledModulePackage e)
    {
        try
        {
            var parent = Path.GetDirectoryName(PackageDir(e.Module, e.PackageId, e.Current))!;
            if (!Directory.Exists(parent))
                return;
            foreach (var dir in Directory.GetDirectories(parent))
            {
                var name = Path.GetFileName(dir);
                if (ModulePackageFormat.ParseVersion(name) is null)
                    continue; // папка второго пакета того же модуля, не версия
                if (name != e.Current && name != e.Previous && SharesDirWithOther(Load(), e.PackageId, dir) is null) // 2026-12-24 (М-1): версию соседнего пакета не трогаем
                    TryDeleteDir(dir);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Модули: старые версии «{e.PackageId}» не удалены ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>2026-12-23: касса и программа владельца (--owner) на одном ПК делят папку модулей — изменения идут под замком-файлом Modules\.lock
    /// и с перечитыванием modules.json (другой процесс мог его поменять). Замок не взялся за 15 с — продолжаем без него (запись всё равно атомарная).</summary>
    private IDisposable? ProcessLock()
    {
        _packages = null;
        try { Directory.CreateDirectory(Root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        var path = Path.Combine(Root, ".lock");
        for (var i = 0; i < 150; i++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        }
        PosLogger.Log("Модули: замок папки модулей занят 15 с — продолжаем без него.", "WARNING");
        return null;
    }

    private Dictionary<string, InstalledModulePackage> Load()
    {
        if (_packages is not null)
            return _packages;
        var result = new Dictionary<string, InstalledModulePackage>(StringComparer.Ordinal);
        try
        {
            var text = AtomicFile.ReadAllText(IndexPath);
            if (!string.IsNullOrWhiteSpace(text))
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("packages", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var el in arr.EnumerateArray())
                    {
                        var p = new InstalledModulePackage
                        {
                            PackageId = ModuleManifest.Str(el, "package_id") ?? "",
                            Module = ModuleManifest.Str(el, "module") ?? "",
                            Kind = ModuleManifest.Str(el, "kind") ?? "",
                            Current = ModuleManifest.Str(el, "current") ?? "",
                            Previous = ModuleManifest.Str(el, "previous"),
                            Sha256 = ModuleManifest.Str(el, "sha256") ?? "",
                            State = Enum.TryParse<ModuleInstallState>(ModuleManifest.Str(el, "state"), true, out var st) ? st : ModuleInstallState.Ok,
                            Reason = ModuleManifest.Str(el, "reason") ?? "",
                            UpdatedAtUtc = DateTime.TryParse(ModuleManifest.Str(el, "updated_at"), CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : DateTime.MinValue,
                        };
                        // Запись с кривыми полями пропускаем (не даём ей задать путь вне папки модулей).
                        if (ModulePackageFormat.IsValidModuleCode(p.Module) && ModulePackageFormat.IsValidPackageId(p.PackageId, p.Module)
                            && ModulePackageFormat.ParseVersion(p.Current) is not null
                            && (p.Previous is null || ModulePackageFormat.ParseVersion(p.Previous) is not null))
                            result[p.PackageId] = p;
                    }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Модули: modules.json не прочитан ({ex.Message}) — считаем, что пакетов нет.", "WARNING");
        }
        _packages = result;
        return result;
    }

    private void Save(Dictionary<string, InstalledModulePackage> all)
    {
        Directory.CreateDirectory(Root);
        var json = JsonSerializer.Serialize(new
        {
            v = 1,
            packages = all.Values.OrderBy(p => p.PackageId, StringComparer.Ordinal).Select(p => new Dictionary<string, object?>
            {
                ["package_id"] = p.PackageId, ["module"] = p.Module, ["kind"] = p.Kind, ["current"] = p.Current, ["previous"] = p.Previous,
                ["sha256"] = p.Sha256, ["state"] = p.State.ToString().ToLowerInvariant(), ["reason"] = p.Reason,
                ["updated_at"] = p.UpdatedAtUtc.ToString("o", CultureInfo.InvariantCulture),
            }),
        }, new JsonSerializerOptions { WriteIndented = true });
        AtomicFile.WriteAllText(IndexPath, json);
    }

    private static InstalledModulePackage Clone(InstalledModulePackage p) => new()
    {
        PackageId = p.PackageId, Module = p.Module, Kind = p.Kind, Current = p.Current, Previous = p.Previous, Sha256 = p.Sha256,
        State = p.State, Reason = p.Reason, UpdatedAtUtc = p.UpdatedAtUtc,
    };

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { PosLogger.Log($"Модули: обработчик изменения упал ({ex.Message}).", "WARNING"); }
    }

    internal static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Модули: папка не удалена ({ex.Message}).", "WARNING");
        }
    }
}
