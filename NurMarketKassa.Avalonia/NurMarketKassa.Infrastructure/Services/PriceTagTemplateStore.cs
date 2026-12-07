using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>Хранит пользовательский шаблон ценника на диске (один шаблон на машину/кассу),
/// отдельно от шаблона этикетки (<see cref="LabelTemplateStore"/>) — те же типы данных
/// (<see cref="LabelTemplate"/>), но разные файлы, чтобы кастомизация ценника и этикетки не
/// путались друг с другом (2026-09-06, "Пользовательский шаблон" рядом с 6 готовыми пресетами
/// ценника).</summary>
public static class PriceTagTemplateStore
{
    private static readonly string FilePath = Path.Combine(
        NurMarketKassa.Services.AppPaths.Roaming,
        NurMarketKassa.Services.AppMode.DataFolderName, "price-tag-template.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly string MarkerPath = Path.Combine(
        NurMarketKassa.Services.AppPaths.Roaming,
        NurMarketKassa.Services.AppMode.DataFolderName, "price-tag-template.migrated");

    /// <summary>2026-12-07 (окно «Массовая печать ценников» убрано, владелец: «единый редактор, шаблоны»): прежний «Свой» шаблон ценника, ещё не перенесённый в «Мои шаблоны»
    /// (<see cref="LabelDesignLibrary.MigrateOldPriceTagTemplate"/>). null — файла нет или уже перенесён. Сам файл не удаляется (ничего не теряется).</summary>
    public static LabelTemplate? TakeForMigration()
    {
        try
        {
            if (!File.Exists(FilePath) || File.Exists(MarkerPath))
                return null;
            var template = JsonSerializer.Deserialize<LabelTemplate>(File.ReadAllText(FilePath), JsonOptions);
            return template;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Price tag template migration read failed: {ex.GetType().Name}", "WARNING");
            return null;
        }
    }

    /// <summary>Отметить, что прежний шаблон ценника перенесён (повторно не переносится, даже если его удалили из «Моих шаблонов»).</summary>
    public static void MarkMigrated()
    {
        try
        {
            File.WriteAllText(MarkerPath, "1");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Price tag template migration marker failed: {ex.GetType().Name}", "WARNING");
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
            PosLogger.Log($"Price tag template load failed: {ex.GetType().Name}", "WARNING");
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
            PosLogger.Log($"Price tag template save failed: {ex.GetType().Name}", "ERROR");
        }
    }
}
