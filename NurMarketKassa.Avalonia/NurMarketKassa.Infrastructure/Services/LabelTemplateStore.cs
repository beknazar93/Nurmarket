using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>Хранит пользовательский шаблон этикетки на диске (один шаблон на машину/кассу).</summary>
public static class LabelTemplateStore
{
    private static readonly string FilePath = Path.Combine(
        NurMarketKassa.Services.AppPaths.Roaming,
        NurMarketKassa.Services.AppMode.DataFolderName, "label-template.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>2026-12-07: рабочий шаблон редактора уже сохранён на этом компьютере (файл есть). Нужен «Печати»: у кого шаблон есть, печатается он (QuickLabelSettings.CreateDefault).</summary>
    public static bool Exists
    {
        get
        {
            try { return File.Exists(FilePath); }
            catch (IOException) { return false; }
        }
    }

    public static LabelTemplate Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var template = JsonSerializer.Deserialize<LabelTemplate>(File.ReadAllText(FilePath), JsonOptions);
                if (template is not null)
                    return template;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Label template load failed: {ex.GetType().Name}", "WARNING");
        }
        return LabelTemplate.CreateDefault();
    }

    /// <summary>2026-10-20, этап О9б: стенд снимков (без экрана) выставляет true отражением ДО создания окон — Save ничего
    /// не пишет на диск (как _persistenceDisabled у UserPreferences и LabelScaleStore). В программе всегда false.</summary>
#pragma warning disable CS0649 // выставляется стендом отражением
    private static bool _persistenceDisabled;
#pragma warning restore CS0649

    public static void Save(LabelTemplate template)
    {
        if (_persistenceDisabled)
            return;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir!);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(template, JsonOptions)); // 2026-11-01 (аудит 10 из 10, Н-07): без риска полфайла
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Label template save failed: {ex.GetType().Name}", "ERROR");
        }
    }
}
