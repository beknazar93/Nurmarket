using System.Text.Json;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-04 (этап 4 «касса и программа владельца вместе»): весы программы владельца этого ПК — для кассы на «Старте», «Мини» и «Своё».
/// Файл %APPDATA%\NurMarketOwner\label-scales.json открывается ТОЛЬКО на чтение.</summary>
public static partial class LabelScaleStore
{
    /// <summary>Начало имени запасной копии списка весов кассы, снятой перед заменой копией владельца (см. CompanyStoreRegistry).</summary>
    public const string BackupPrefix = "label-scales.before-owner-copy-";

    private static (string Path, DateTime Written, long Length, FileModel? Model) _ownerRead;

    private static FileModel? ReadOwnerModel()
    {
        var path = Path.Combine(UserPreferences.OwnerDataDir, FileName);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return null;
            if (_ownerRead.Path != path || _ownerRead.Written != info.LastWriteTimeUtc || _ownerRead.Length != info.Length)
                _ownerRead = (path, info.LastWriteTimeUtc, info.Length, ParseOwner(path));
            return _ownerRead.Model;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Весы программы владельца не прочитаны ({ex.Message}).", "WARNING");
            return null;
        }
    }

    private static FileModel? ParseOwner(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var model = JsonSerializer.Deserialize<FileModel>(stream, Json);
        return model?.Scales is { Count: > 0 } ? Normalize(model) : null;
    }

    /// <summary>Настроенные весы программы владельца этой же компании (адрес, автоотправка или отправленные товары); пусто — копировать нечего. Менять эти объекты нельзя.</summary>
    public static IReadOnlyList<LabelScaleProfile> OwnerScales() =>
        UserPreferences.OwnerProgramSameCompany && ReadOwnerModel() is { } model && model.Scales.Any(IsConfigured)
            ? model.Scales
            : Array.Empty<LabelScaleProfile>();

    /// <summary>В программе владельца на этом ПК включена действующая автоотправка на весы с этим адресом.</summary>
    public static bool OwnerAutoSendsTo(string? address)
    {
        var ip = (address ?? "").Trim();
        return ip.Length > 0 && ReadOwnerModel()?.Scales.Any(s =>
            s.AutoSend && (!s.AutoSendByDefault || s.SentPlus.Count > 0)
            && string.Equals((s.Ip ?? "").Trim(), ip, StringComparison.OrdinalIgnoreCase)) == true;
    }

    /// <summary>Здесь уже есть свои настройки весов — заменять их копией можно только с отдельным согласием.</summary>
    public static bool HasOwnSettings()
    {
        var p = UserPreferences.Instance;
        return Model.Scales.Count > 1
               || Model.Scales.Any(s => IsConfigured(s) || s.Categories.Count > 0 || s.ProductIds.Count > 0 || s.PluNumbers.Count > 0 || s.Hotkeys.Count > 0 || s.BarcodeCodes.Count > 0)
               || new[] { p.ScaleNetworkIp, p.TmScaleIp, p.RongtaScaleIp, p.MassaKScaleIp, ShtrikhPcSettings.Current.Folder, CasScaleSettings.Current.Ip }.Any(v => !string.IsNullOrWhiteSpace(v));
    }

    /// <summary>Копия весов программы владельца: список весов и настройки весов с этикетками. Прежний список этой программы остаётся рядом (запасная копия).
    /// Автоотправка в копии выключена — её включают здесь отдельно, с предупреждением. null — копировать нечего или не получилось (тогда ничего не изменено).</summary>
    internal static string? ReplaceWithOwnerScales()
    {
        if (!UserPreferences.OwnerProgramSameCompany)
            return null;
        try
        {
            var model = ParseOwner(Path.Combine(UserPreferences.OwnerDataDir, FileName)); // свежее чтение: этот экземпляр станет нашим списком
            if (model is null || !model.Scales.Any(IsConfigured))
                return null;
            foreach (var s in model.Scales)
            {
                s.AutoSend = s.AutoSendByDefault = s.AutoSendInKassa = s.AutoSendDespiteOwner = false;
                s.AutoSendAt = s.AutoSendRetryAt = null;
                s.AutoSendCount = 0;
                s.AutoSendError = null;
            }
            var mine = FilePath(AppMode.DataFolderName);
            var backup = "";
            if (File.Exists(mine))
            {
                backup = Path.Combine(Path.GetDirectoryName(mine)!, BackupPrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".json");
                File.Copy(mine, backup);
            }
            if (!UserPreferences.ApplyOwnerLabelScaleSettings())
                return null;
            _model = model;
            Activate(Active); // пишет адрес выбранных весов в настройки и сохраняет оба файла
            return backup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Копия настроек весов из программы владельца не выполнена ({ex.Message}).", "WARNING");
            return null;
        }
    }
}
