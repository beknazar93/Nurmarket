using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-10, владелец: «на андройде сделай оптимизацию» (продолжение «Старт — касса и программа владельца вместе»): на Android тоже
// не показывать программу владельца на «Старте», «Мини», «Своём» — всё в кассе. В APK два значка («Касса» и «Владелец»); значок владельца
// включается и выключается (PackageManager), а правила те же, что у ярлыка Windows (OwnerShortcutFlow): новая установка на этих тарифах —
// значок прячется сам; у действующих — один раз «Основное теперь есть в кассе» (убрать только по нажатию); переход на «Стандарт» — значок вернётся.
// Программа и данные владельца (папка NurMarketOwner) не удаляются.

/// <summary>Значок «NurCRM Владелец» на Android (задаёт Android-проект).</summary>
public interface IOwnerIconPlatform
{
    /// <summary>Значок виден в списке приложений.</summary>
    bool Enabled { get; }
    void SetEnabled(bool enabled);
    /// <summary>Программа ни разу не обновлялась с установки (первая установка, а не обновление старой).</summary>
    bool FirstInstall { get; }
    void Launch();
}

/// <summary>Хозяин правил <see cref="OwnerShortcutFlow"/> для Android. Отметки — файл в папке кассы.</summary>
public sealed class OwnerIconHost : IOwnerShortcutHost
{
    private const string HistoryNote = "history", ChoiceNote = "choice", FirstInstallNote = "first-install";
    private const string Created = "created", Refused = "refused", ByTariff = "by-tariff";

    private readonly IOwnerIconPlatform _platform;
    private readonly string _stateFile;

    public OwnerIconHost(IOwnerIconPlatform platform, string? stateFile = null)
    {
        _platform = platform;
        _stateFile = stateFile ?? Path.Combine(AppPaths.KassaLocal, "owner-icon.state");
    }

    public bool Supported => !AppMode.IsOwner;

    public bool CreatesMissingSilently => false;

    /// <summary>Первая установка, выбор ещё не сделан. «Первая установка» запоминается при первой проверке: обновление до прихода тарифа её не отменит.</summary>
    public bool ChoicePending
    {
        get
        {
            if (ReadNote(ChoiceNote) is not null)
                return false;
            var first = ReadNote(FirstInstallNote);
            if (first is null)
            {
                first = _platform.FirstInstall ? "1" : "0";
                WriteNote(FirstInstallNote, first);
            }
            return first == "1";
        }
    }

    public OwnerShortcutHistory History => ReadNote(HistoryNote) switch
    {
        Created => OwnerShortcutHistory.Created,
        Refused => OwnerShortcutHistory.Refused,
        ByTariff => OwnerShortcutHistory.SkippedByTariff,
        _ => OwnerShortcutHistory.None,
    };

    // Значок в APK есть всегда; пока выбор на новой установке не сделан, считаем его «не поставленным» — решит тариф.
    public bool Installed => _platform.Enabled && !ChoicePending;

    public bool OwnShortcutInstalled => Installed;

    public bool Create()
    {
        _platform.SetEnabled(true);
        return _platform.Enabled;
    }

    public void Remove()
    {
        _platform.SetEnabled(false);
        WriteNote(HistoryNote, Refused);
        ClearChoicePending();
    }

    public void MarkCreated() => WriteNote(HistoryNote, Created);

    /// <summary>Новая установка на «Старте»: прячем значок. Если владелец уже успел поработать в своей программе (есть неотправленное, черновик
    /// или она открыта) — значок оставляем, чтобы не потерять доступ к этим данным.</summary>
    public void MarkSkippedByTariff()
    {
        if (_platform.Enabled && OwnerDataProbe.Check() != OwnerDataState.Clean)
        {
            WriteNote(HistoryNote, Created);
            PosLogger.Log("Программа владельца (Android): в её данных есть незаконченное — значок оставлен.", "INFO");
            return;
        }
        _platform.SetEnabled(false);
        WriteNote(HistoryNote, ByTariff);
    }

    public void ClearChoicePending() => WriteNote(ChoiceNote, "done");

    public string? ReadNote(string name) => ReadNotes().GetValueOrDefault(name);

    public void WriteNote(string name, string? value)
    {
        try
        {
            var notes = ReadNotes();
            if (value is null ? !notes.Remove(name) : notes.GetValueOrDefault(name) == value)
                return;
            if (value is not null)
                notes[name] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!);
            AtomicFile.WriteAllText(_stateFile, string.Join('\n', notes.Select(n => n.Key + "=" + n.Value)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Программа владельца (Android): отметка «{name}» не записана: {ex.Message}", "WARNING");
        }
    }

    private Dictionary<string, string> ReadNotes()
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(_stateFile))
                foreach (var line in File.ReadAllLines(_stateFile))
                    if (line.IndexOf('=') is > 0 and var at)
                        notes[line[..at]] = line[(at + 1)..];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Программа владельца (Android): отметки не прочитаны: {ex.Message}", "WARNING");
        }
        return notes;
    }

    /// <summary>Карточка «Программа владельца» в настройках: вернуть или убрать значок вручную.</summary>
    public void ApplyChoice(bool withOwner)
    {
        if (withOwner)
        {
            Create();
            MarkCreated();
            WriteNote(OwnerShortcutFlow.RemovalOfferedNote, "chosen"); // сам вернул — убрать не предлагаем
            ClearChoicePending();
        }
        else
            Remove();
        PosLogger.Log(withOwner ? "Программа владельца (Android): значок включён вручную." : "Программа владельца (Android): значок убран вручную.", "INFO");
    }
}
