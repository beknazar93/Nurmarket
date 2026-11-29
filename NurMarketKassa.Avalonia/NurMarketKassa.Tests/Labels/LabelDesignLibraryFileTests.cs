using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-28 (правило владельца «обновление не теряет сохранённое у клиентов»): «Мои шаблоны», которые жили только в файле
/// barcode-print-settings.json (до 21.11), не пропадают, если первым к списку обратился редактор ценников, а не «Печать».</summary>
[Collection("LabelDesignLibrary")]
public sealed class LabelDesignLibraryFileTests : IDisposable
{
    private readonly string? _cloud = UserPreferences.Instance.LabelDesignsJson;

    public void Dispose()
    {
        LabelDesignLibrary.ResetForTests();
        UserPreferences.Instance.LabelDesignsJson = null;
        LabelDesignLibrary.Shared.Clear();
        BarcodePrintSettingsStore.Save(new BarcodePrintSettings { Presets = new List<BarcodeLabelPreset>() });
        UserPreferences.Instance.LabelDesignsJson = _cloud;
        LabelDesignLibrary.ResetForTests();
    }

    [Fact]
    public void FilePresets_AreKept_WhenTheEditorReadsTheListFirst()
    {
        // Файл настроек печати со «своим» шаблоном, общих настроек магазина ещё нет (как у клиента до 21.11).
        LabelDesignLibrary.ResetForTests();
        var filePresets = new List<BarcodeLabelPreset> { new() { Name = "Из файла", Template = new LabelTemplate { WidthMm = 58, HeightMm = 40 }, DefaultCopies = 2 } };
        BarcodePrintSettingsStore.Save(new BarcodePrintSettings { Presets = filePresets });
        UserPreferences.Instance.LabelDesignsJson = null;
        LabelDesignLibrary.ResetForTests();

        // Первым список читает редактор (Shared), а не окно печати.
        LabelDesignLibrary.Shared.Select(p => p.Name).Should().Equal("Из файла");

        // Сохранение нового шаблона в редакторе не стирает старый ни в списке, ни в файле.
        LabelDesignLibrary.Upsert("Новый", new LabelTemplate());
        LabelDesignLibrary.ResetForTests();
        UserPreferences.Instance.LabelDesignsJson = null;
        BarcodePrintSettingsStore.Load().Presets.Select(p => p.Name).Should().Equal("Из файла", "Новый");
    }
}
