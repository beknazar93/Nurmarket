using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>Ярлык «NurMarket Владелец» (2026-09-26). Программа владельца ставится вместе с кассой:
/// это тот же exe с ключом --owner (см. AppMode), поэтому и обновляется она вместе с кассой.
/// Ярлык создаётся при установке и при обновлении — при обновлении один раз, чтобы удалённый
/// владельцем ярлык не возвращался с каждой версией; при удалении кассы убирается.
///
/// Вызывается из хуков Velopack (Program.Main) — там на всё 15–30 секунд, поэтому только
/// файловые операции, без окон.
///
/// 2026-09-30, владелец: «в новых установках не устанавливается админка — срочно». Ярлык делался
/// через COM «WScript.Shell»: на компьютерах, где Windows Script Host отключён или его блокирует
/// антивирус, создание молча падало (исключение глоталось), и программы владельца у клиента не
/// было вовсе — другого способа её открыть нет. Теперь: (1) ярлык пишется напрямую системным
/// IShellLinkW, без WScript; (2) касса при каждом обычном запуске досоздаёт ярлык, если отметки
/// «создан» ещё нет (хук установки не сработал); (3) итог пишется в Logs\owner-shortcut.log.
///
/// 2026-12-04 (этап 3 «касса и программа владельца вместе»): ставить ли ярлык, решается после первого входа по тарифу (OwnerShortcutFlow);
/// здесь — сами ярлыки и отметки, в том числе значок Linux (~/.local/share/applications/nurmarket-owner.desktop).</summary>
public static class OwnerShortcuts
{
    // 2026-12-04: подмены для тестов (настоящие рабочий стол, «Пуск» и папку установки тесты не трогают).
    public static string? RootDirOverride { get; set; }
    public static string[]? FoldersOverride { get; set; }
    public static bool? LinuxOverride { get; set; }
    public static string? ExeOverride { get; set; }
    public static Action? LaunchOverride { get; set; }

    private static bool IsLinux => LinuxOverride ?? OperatingSystem.IsLinux();
    private static bool IsDesktopWindows => LinuxOverride != true && OperatingSystem.IsWindows();
    private static string? Exe => ExeOverride ?? Environment.ProcessPath;

    private const string LinuxOwnerFile = "nurmarket-owner.desktop";
    private const string LinuxKassaFile = "nurmarket-kassa.desktop";
    private const string LinuxScript = "install-desktop.sh";
    private const string StateFile = "owner-shortcut.state";
    private const string ShortcutName = "NurCRM Владелец";
    // 2026-10-29: программа теперь называется NurCRM; ярлык со старым именем переносим на новое (MigrateLegacyShortcuts).
    private const string LegacyShortcutName = "NurMarket Владелец";
    private const string CreatedMarker = "owner-shortcut.created";
    // 2026-10-30: ярлык самой кассы: Velopack называет его по packTitle (теперь «NurCRM Kassa»), прежний — «NurMarket Kassa».
    private const string KassaShortcutName = "NurCRM Kassa";
    private const string LegacyKassaShortcutName = "NurMarket Kassa";

    /// <summary>2026-09-30, владелец: «при установке сделай так, чтобы можно было установить обе
    /// программы или только кассу». Установщик Velopack своих вопросов не задаёт, поэтому хук
    /// установки только ставит эту отметку (на Linux — install-desktop.sh при первой установке).
    /// 2026-12-04: выбор решается после первого входа, когда известен тариф (OwnerShortcutFlow).
    /// При обновлениях отметки нет — у клиентов ничего не меняется.</summary>
    private const string ChoicePendingMarker = "install-choice.pending";

    /// <summary>Хук установки (новая установка, не обновление): спросить при первом запуске.</summary>
    public static void MarkInstallChoicePending()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || IsSeparateOwnerPackage() || RootDir() is not { } root)
                return;
            File.WriteAllText(Path.Combine(root, ChoicePendingMarker), DateTimeOffset.Now.ToString("O"));
            Log("новая установка: ярлык программы владельца — после первого входа, по тарифу");
        }
        catch (Exception ex)
        {
            Log($"отметка выбора не записана: {ex.Message}");
        }
    }

    /// <summary>Есть ли на компьютере ярлык программы владельца (рабочий стол или «Пуск»).</summary>
    /// <summary>2026-12-10: Android — значок «NurCRM Владелец» вместо ярлыков (задаёт Android-проект, см. OwnerIconHost).</summary>
    public static IOwnerIconPlatform? IconPlatform
    {
        get => _iconPlatform;
        set
        {
            _iconPlatform = value;
            _iconHost = value is null ? null : new OwnerIconHost(value);
        }
    }

    private static IOwnerIconPlatform? _iconPlatform;
    private static OwnerIconHost? _iconHost;

    public static bool IsInstalled()
    {
        if (_iconPlatform is { } icon)
            return icon.Enabled;
        try
        {
            foreach (var path in OwnerShortcutPaths())
                if (File.Exists(path))
                    return true;
        }
        catch
        {
        }
        return false;
    }

    /// <summary>Отдельная программа владельца (свой пакет с owner.mode) — у неё выбор не нужен.</summary>
    public static bool IsSeparateOwnerInstall => _iconPlatform is null && IsSeparateOwnerPackage();

    /// <summary>Выбор человека: true — касса и программа владельца, false — только касса. Выбор
    /// запоминается отметкой «создан»: касса больше не досоздаёт ярлык сама.</summary>
    public static void ApplyChoice(bool withOwner)
    {
        if (_iconHost is { } iconHost)
        {
            iconHost.ApplyChoice(withOwner);
            return;
        }
        try
        {
            if (RootDir() is { } root)
            {
                var pending = Path.Combine(root, ChoicePendingMarker);
                if (File.Exists(pending))
                    File.Delete(pending);
            }

            if (withOwner)
            {
                EnsureCreated(evenIfCreatedBefore: true);
                WriteNote(NurMarketKassa.Services.OwnerShortcutFlow.RemovalOfferedNote, "chosen"); // 2026-12-04: сам поставил — убрать не предлагаем
            }
            else
            {
                RemoveShortcutsOnly();
                if (MarkerPath() is { } marker)
                    File.WriteAllText(marker, "kassa-only " + DateTimeOffset.Now.ToString("O"));
            }
            Log(withOwner ? "выбор: касса и программа владельца" : "выбор: только касса");
        }
        catch (Exception ex)
        {
            Log($"выбор не применён: {ex.Message}");
        }
    }

    /// <summary>Где лежат отметки: корень установки Velopack (над папкой current), обновления его не трогают. На Linux программа распакована
    /// в обычную папку (над ней — домашняя), поэтому — папка данных кассы.</summary>
    private static string? RootDir()
    {
        if (RootDirOverride is { } over)
            return over;
        if (!IsLinux)
            return Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;
        Directory.CreateDirectory(NurMarketKassa.Services.AppPaths.KassaLocal);
        return NurMarketKassa.Services.AppPaths.KassaLocal;
    }

    private static bool ChoiceIsPending => RootDir() is { } root && File.Exists(Path.Combine(root, ChoicePendingMarker));

    public static void EnsureCreated(bool evenIfCreatedBefore)
    {
        try
        {
            if (!(IsDesktopWindows || IsLinux) || IsSeparateOwnerPackage())
                return;
            if (!evenIfCreatedBefore && ChoiceIsPending)
                return; // 2026-12-04: новая установка ещё не решена (тариф неизвестен) — обновление ярлык не ставит

            var marker = MarkerPath();
            if (!evenIfCreatedBefore && marker != null && File.Exists(marker))
                return;

            var exe = Exe;
            if (string.IsNullOrEmpty(exe))
            {
                Log("нет пути к exe — ярлык не создан");
                return;
            }

            var created = 0;
            foreach (var folder in ShortcutFolders())
            {
                var path = Path.Combine(folder, IsLinux ? LinuxOwnerFile : ShortcutName + ".lnk");
                try
                {
                    if (IsLinux ? CreateDesktopEntry(path, exe) : CreateShortcut(path, exe))
                        created++;
                }
                catch (Exception ex)
                {
                    Log($"ярлык «{path}» не создан: {ex.GetType().Name}: {ex.Message}");
                }
            }

            // Отметку ставим, только если получился хотя бы один ярлык: иначе следующий запуск
            // кассы попробует ещё раз (см. EnsureOnStartup).
            if (created > 0 && marker != null)
                File.WriteAllText(marker, DateTimeOffset.Now.ToString("O"));
            Log($"ярлыков создано: {created} (exe: {exe})");
        }
        catch (Exception ex)
        {
            // Ярлык — удобство: установка и обновление кассы из-за него падать не должны.
            Log($"ошибка: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Обычный запуск кассы. 2026-12-04: здесь (до входа, тариф неизвестен) ничего не спрашиваем и не создаём — новую установку и
    /// несделанный ярлык разбирает OwnerShortcutFlow после входа; только переносим ярлыки со старыми названиями.</summary>
    public static void EnsureOnStartup()
    {
        if (NurMarketKassa.Services.AppMode.IsOwner || !OperatingSystem.IsWindows() || IsSeparateOwnerPackage() || ChoiceIsPending)
            return;

        MigrateLegacyShortcuts();
    }

    /// <summary>2026-10-29: ярлык «NurMarket Владелец» (наш, ведёт на эту кассу с --owner) переименовываем в «NurCRM Владелец».</summary>
    private static void MigrateLegacyShortcuts()
    {
        try
        {
            var exe = Environment.ProcessPath;
            foreach (var folder in ShortcutFolders())
            {
                var old = Path.Combine(folder, LegacyShortcutName + ".lnk");
                var path = Path.Combine(folder, ShortcutName + ".lnk");
                if (!File.Exists(old) || string.IsNullOrEmpty(exe) || !PointsTo(old, exe))
                    continue;
                if (File.Exists(path) || CreateShortcut(path, exe))
                    File.Delete(old);
            }

            // 2026-10-30 (приёмка 1.17.65, «Важно»): Velopack создаёт ярлык кассы по packTitle «NurCRM Kassa», а ярлык прежней установки «NurMarket Kassa» оставался —
            // после обновления на рабочем столе/в «Пуск» было два. Старый ярлык (тот же exe, без --owner) удаляем, если новый уже есть, иначе переименовываем в новый.
            foreach (var folder in ShortcutFolders())
            {
                var oldKassa = Path.Combine(folder, LegacyKassaShortcutName + ".lnk");
                var newKassa = Path.Combine(folder, KassaShortcutName + ".lnk");
                if (!File.Exists(oldKassa) || string.IsNullOrEmpty(exe) || !PointsToKassa(oldKassa, exe))
                    continue;
                var merged = File.Exists(newKassa);
                if (merged)
                    File.Delete(oldKassa);
                else
                    File.Move(oldKassa, newKassa);
                Log($"ярлык кассы «{LegacyKassaShortcutName}» в «{folder}» " + (merged ? "удалён (уже есть «" + KassaShortcutName + "»)" : "переименован в «" + KassaShortcutName + "»"));
            }
        }
        catch (Exception ex)
        {
            Log($"перенос старого ярлыка не удался: {ex.Message}");
        }
    }

    /// <summary>Убрать только ярлыки программы владельца (выбор «только касса» / кнопка в настройках).</summary>
    public static void RemoveShortcutsOnly()
    {
        foreach (var path in OwnerShortcutPaths())
        {
            try
            {
                if (File.Exists(path) && IsOurs(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                Log($"ярлык «{path}» не удалён: {ex.Message}");
            }
        }
    }

    private static IEnumerable<string> OwnerShortcutPaths()
    {
        foreach (var folder in ShortcutFolders())
        {
            if (IsLinux)
                yield return Path.Combine(folder, LinuxOwnerFile);
            else
            {
                yield return Path.Combine(folder, ShortcutName + ".lnk");
                yield return Path.Combine(folder, LegacyShortcutName + ".lnk");
            }
        }
    }

    /// <summary>Ярлык ведёт на эту программу с ключом --owner (чужой с тем же именем не трогаем).</summary>
    private static bool IsOurs(string path)
    {
        if (!IsLinux)
            return PointsTo(path, Exe);
        var exe = Exe;
        return !string.IsNullOrEmpty(exe) && File.ReadAllText(path).Contains($"Exec=\"{exe}\" --owner", StringComparison.Ordinal);
    }

    /// <summary>2026-12-04: значок программы владельца в меню приложений Linux — тот же, что пишет install-desktop.sh.</summary>
    private static bool CreateDesktopEntry(string path, string exe)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } dir)
            return false;
        Directory.CreateDirectory(dir);
        var icon = Path.Combine(Path.GetDirectoryName(dir) ?? dir, "icons", "hicolor", "256x256", "apps", "nurmarket-kassa.png");
        File.WriteAllText(path, string.Join('\n',
            "[Desktop Entry]", "Type=Application", "Name=NurCRM Owner", "Name[ru]=NurCRM Владелец", "Comment=Программа владельца NurCRM",
            $"Exec=\"{exe}\" --owner", $"Path={Path.GetDirectoryName(exe)}", $"Icon={icon}", "Terminal=false", "Categories=Office;Finance;",
            "StartupWMClass=NurMarketKassa.Avalonia", ""), new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        return true;
    }

    /// <summary>2026-12-04: открыть программу владельца (тот же exe с ключом --owner).</summary>
    public static void LaunchOwner()
    {
        if (LaunchOverride is { } launch)
        {
            launch();
            return;
        }
        if (_iconPlatform is { } icon)
        {
            icon.Launch();
            return;
        }
        if (Exe is not { Length: > 0 } exe)
            return;
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--owner")
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
        });
    }

    // ── 2026-12-04: хозяин правил OwnerShortcutFlow ──────────────────────────────────────

    public static NurMarketKassa.Services.IOwnerShortcutHost Host => (NurMarketKassa.Services.IOwnerShortcutHost?)_iconHost ?? FileHost;

    private static readonly FlowHost FileHost = new();

    private static string? ReadNote(string name) => ReadNotes().GetValueOrDefault(name);

    private static Dictionary<string, string> ReadNotes()
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (RootDir() is { } root && Path.Combine(root, StateFile) is var file && File.Exists(file))
            foreach (var line in File.ReadAllLines(file))
                if (line.IndexOf('=') is > 0 and var at)
                    notes[line[..at]] = line[(at + 1)..];
        return notes;
    }

    private static void WriteNote(string name, string? value)
    {
        try
        {
            if (RootDir() is not { } root)
                return;
            var notes = ReadNotes();
            if (value is null ? !notes.Remove(name) : notes.GetValueOrDefault(name) == value)
                return;
            if (value is not null)
                notes[name] = value;
            NurMarketKassa.Services.AtomicFile.WriteAllText(Path.Combine(root, StateFile), string.Join('\n', notes.Select(n => n.Key + "=" + n.Value)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"отметка «{name}» не записана: {ex.Message}");
        }
    }

    private static void WriteMarker(string text)
    {
        if (MarkerPath() is { } marker)
            File.WriteAllText(marker, text + DateTimeOffset.Now.ToString("O"));
    }

    private sealed class FlowHost : NurMarketKassa.Services.IOwnerShortcutHost
    {
        // Только установленная программа: Velopack кладёт в корень Update.exe; на Linux рядом с программой лежит install-desktop.sh.
        // Запуск из сборки, тесты и стенды (NURMARKET_DATA_ROOT) ярлыки сами не трогают.
        public bool Supported =>
            !NurMarketKassa.Services.AppMode.IsOwner && !IsSeparateOwnerPackage()
            && (FoldersOverride is not null
                || (NurMarketKassa.Services.AppPaths.DataRootOverride is null
                    && (OperatingSystem.IsWindows() ? RootDir() is { } root && File.Exists(Path.Combine(root, "Update.exe"))
                        : OperatingSystem.IsLinux() && File.Exists(Path.Combine(AppContext.BaseDirectory, LinuxScript)))));

        public bool CreatesMissingSilently => !IsLinux;

        public bool ChoicePending => ChoiceIsPending;

        public NurMarketKassa.Services.OwnerShortcutHistory History
        {
            get
            {
                if (MarkerPath() is { } marker && File.Exists(marker))
                {
                    var text = File.ReadAllText(marker);
                    return text.StartsWith("kassa-only", StringComparison.Ordinal) ? NurMarketKassa.Services.OwnerShortcutHistory.Refused
                        : text.StartsWith("by-tariff", StringComparison.Ordinal) ? NurMarketKassa.Services.OwnerShortcutHistory.SkippedByTariff
                        : NurMarketKassa.Services.OwnerShortcutHistory.Created;
                }
                // Linux, значки ставил прежний скрипт (отметок нет): есть значок кассы, а значка владельца нет — убрали сами.
                if (IsLinux && !ChoiceIsPending && !IsInstalled() && ShortcutFolders().Any(f => File.Exists(Path.Combine(f, LinuxKassaFile))))
                    return NurMarketKassa.Services.OwnerShortcutHistory.Created;
                return NurMarketKassa.Services.OwnerShortcutHistory.None;
            }
        }

        public bool Installed => IsInstalled();

        public bool OwnShortcutInstalled
        {
            get
            {
                try { return OwnerShortcutPaths().Any(p => File.Exists(p) && IsOurs(p)); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Log($"ярлык не прочитан: {ex.Message}");
                    return false;
                }
            }
        }

        public bool Create()
        {
            EnsureCreated(evenIfCreatedBefore: true);
            return IsInstalled();
        }

        public void Remove() => ApplyChoice(withOwner: false);

        public void MarkCreated() => WriteMarker("");

        public void MarkSkippedByTariff() => WriteMarker("by-tariff ");

        public void ClearChoicePending()
        {
            if (RootDir() is { } root)
                File.Delete(Path.Combine(root, ChoicePendingMarker));
        }

        public string? ReadNote(string name) => OwnerShortcuts.ReadNote(name);

        public void WriteNote(string name, string? value) => OwnerShortcuts.WriteNote(name, value);
    }

    public static void Remove()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || IsSeparateOwnerPackage())
                return;

            var exe = Exe;
            foreach (var folder in ShortcutFolders())
            foreach (var name in new[] { ShortcutName, LegacyShortcutName })
            {
                var path = Path.Combine(folder, name + ".lnk");
                // Чужой ярлык с тем же именем (например, отдельной установки владельца) не трогаем.
                if (File.Exists(path) && PointsTo(path, exe))
                    File.Delete(path);
            }

            if (MarkerPath() is { } marker && File.Exists(marker))
                File.Delete(marker);
        }
        catch
        {
        }
    }

    /// <summary>Старый отдельный пакет владельца (owner.mode рядом с exe) — у него свои ярлыки.</summary>
    private static bool IsSeparateOwnerPackage() =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, NurMarketKassa.Services.AppMode.OwnerMarkerFile));

    /// <summary>Отметка лежит в корне установки (над папкой current), которую обновления не трогают.</summary>
    private static string? MarkerPath() => RootDir() is { } root ? Path.Combine(root, CreatedMarker) : null;

    // 2026-12-04: при подменённой папке данных (тесты, стенд) без подмены папок настоящие рабочий стол, «Пуск» и меню приложений не видны и не меняются.
    private static string[] ShortcutFolders() =>
        FoldersOverride
        ?? (NurMarketKassa.Services.AppPaths.DataRootOverride is not null ? []
            : IsLinux ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "applications")]
            :
            [
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            ]);

    private static bool CreateShortcut(string path, string exe)
    {
        if (string.IsNullOrEmpty(Path.GetDirectoryName(path)) || !Directory.Exists(Path.GetDirectoryName(path)))
            return false;

        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(exe);
            link.SetArguments("--owner");
            link.SetWorkingDirectory(Path.GetDirectoryName(exe) ?? "");
            link.SetIconLocation(exe, 0);
            link.SetDescription("NurCRM Владелец — склад, продажи, финансы и зарплата");
            ((IPersistFile)link).Save(path, true);
            return File.Exists(path);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    /// <summary>2026-10-30: ярлык самой кассы (ведёт на этот exe и не несёт --owner).</summary>
    private static bool PointsToKassa(string path, string? exe)
    {
        if (string.IsNullOrEmpty(exe))
            return false;

        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            var args = new StringBuilder(1024);
            link.GetArguments(args, args.Capacity);
            return string.Equals(target.ToString(), exe, StringComparison.OrdinalIgnoreCase)
                   && !args.ToString().Contains("--owner", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    private static bool PointsTo(string path, string? exe)
    {
        if (string.IsNullOrEmpty(exe))
            return false;

        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            var args = new StringBuilder(1024);
            link.GetArguments(args, args.Capacity);
            return string.Equals(target.ToString(), exe, StringComparison.OrdinalIgnoreCase)
                   && args.ToString().Contains("--owner", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    /// <summary>Журнал ярлыка: в хуке установки PosLogger ещё не настроен, пишем файлом рядом с
    /// журналом кассы (%LOCALAPPDATA%\NurMarketKassa\Logs).</summary>
    private static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(NurMarketKassa.Services.AppPaths.KassaLocal, "Logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "owner-shortcut.log"),
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    // ── Системный ярлык Windows (IShellLinkW + IPersistFile), без WScript ─────────────────

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
