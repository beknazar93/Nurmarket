using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-12-07 (владелец: «почему массовая печать ценников открывает другое и другой редактор! где единый редактор? где шаблоны!»): кнопка «Печать» печатает выбранный шаблон —
/// рабочий шаблон единого редактора, готовый, из «Моих шаблонов» или «Быструю» раскладку по галочкам (один из шаблонов). Прежние виды ценников окна «Массовая печать ценников»
/// стали готовыми шаблонами. Старые настройки без выбора шаблона печатают как раньше (по галочкам); прежний «Свой» шаблон ценника переносится в «Мои шаблоны» один раз.</summary>
[Collection("LabelDesignLibrary")]
public sealed class UnifiedTemplatesTests : IDisposable
{
    private readonly string? _quick = UserPreferences.Instance.QuickLabelsJson;
    private readonly string? _cloud = UserPreferences.Instance.LabelDesignsJson;

    public void Dispose()
    {
        UserPreferences.Instance.QuickLabelsJson = _quick;
        LabelDesignLibrary.ResetForTests();
        UserPreferences.Instance.LabelDesignsJson = null;
        LabelDesignLibrary.Shared.Clear();
        BarcodePrintSettingsStore.Save(new BarcodePrintSettings { Presets = new List<BarcodeLabelPreset>() });
        UserPreferences.Instance.LabelDesignsJson = _cloud;
        LabelDesignLibrary.ResetForTests();
    }

    [Fact]
    public void OldSettingsWithoutTemplate_PrintByTicks_AsBefore_AndDoNotWriteTheNewField()
    {
        var s = QuickLabelSettings.Parse("{\"Kind\":0,\"Tag\":{\"Frame\":true,\"Price\":true,\"Barcode\":true,\"WidthMm\":57,\"HeightMm\":38},\"Label\":{\"WidthMm\":40,\"HeightMm\":30}}");
        s.TemplateId.Should().BeNull();
        s.UsesQuickLayout.Should().BeTrue("у клиента с прежними настройками печать не меняется после обновления");
        s.ToJson().Should().NotContain("TemplateId", "поле в старый файл не добавляется, пока шаблон не выбран");
        var t = QuickLabelPlan.BuildTemplateFor(s, new LabelTemplate { WidthMm = 100, HeightMm = 70 });
        (t.WidthMm, t.HeightMm).Should().Be((57, 38), "размер — из настройки «Быстрой», а не из рабочего шаблона");
    }

    [Fact]
    public void ChosenTemplate_IsSavedAndRead_AndOldFieldsKept()
    {
        var s = QuickLabelSettings.CreateDefault();
        s.Tag.Frame = false;
        s.TemplateId = "preset:tag_qr";
        var back = QuickLabelSettings.Parse(s.ToJson());
        back.TemplateId.Should().Be("preset:tag_qr");
        back.UsesQuickLayout.Should().BeFalse();
        back.Tag.Frame.Should().BeFalse("остальные настройки не потеряны");
    }

    [Fact]
    public void WorkTemplate_IsPrintedAsIs_WithItsOwnSizeAndLayout()
    {
        var work = new LabelTemplate { WidthMm = 58, HeightMm = 40, Frame = true };
        work.Price.FontSizePx = 33;
        var s = new QuickLabelSettings { TemplateId = QuickLabelSettings.TemplateWork };
        var t = QuickLabelPlan.BuildTemplateFor(s, work);
        (t.WidthMm, t.HeightMm, t.Frame, t.Price.FontSizePx).Should().Be((58, 40, true, 33));
        ReferenceEquals(t, work).Should().BeFalse("печать работает с копией, редактор не затрагивается");
        t.PluBand.Should().BeFalse();
        s.Tag.Plu = true;
        QuickLabelPlan.BuildTemplateFor(s, work).PluBand.Should().BeTrue("«ПЛУ крупно» работает и с шаблоном редактора");
        work.PluBand.Should().BeFalse();
    }

    [Fact]
    public void PresetAndMine_AreResolved_UnknownFallsBackToWork()
    {
        var work = new LabelTemplate { WidthMm = 70, HeightMm = 50 };
        var preset = QuickLabelPlan.BuildTemplateFor(new QuickLabelSettings { TemplateId = "preset:tag_qr" }, work);
        (preset.WidthMm, preset.HeightMm, preset.BarcodeFormat).Should().Be((40, 30, LabelBarcodeFormat.QrCode));

        LabelDesignLibrary.ResetForTests();
        LabelDesignLibrary.Shared.Clear();
        LabelDesignLibrary.Upsert("Мой тест", new LabelTemplate { WidthMm = 60, HeightMm = 45 });
        var mine = QuickLabelPlan.BuildTemplateFor(new QuickLabelSettings { TemplateId = "mine:Мой тест" }, work);
        (mine.WidthMm, mine.HeightMm).Should().Be((60, 45));

        foreach (var unknown in new[] { "preset:нет", "mine:нет", "что-то" })
        {
            var t = QuickLabelPlan.BuildTemplateFor(new QuickLabelSettings { TemplateId = unknown }, work);
            (t.WidthMm, t.HeightMm).Should().Be((70, 50), "удалённый или переименованный шаблон — рабочий, печать не падает: " + unknown);
        }
    }

    [Fact]
    public void FormerPriceTagKinds_AreReadyTemplates()
    {
        foreach (var id in new[] { "tag_simple", "tag_barcode", "tag_promo", "tag_detailed", "tag_qr", "tag_hardware" })
            LabelDesignPresets.ById(id).Should().NotBeNull("прежний вид ценника — готовый шаблон: " + id);
        var detailed = LabelDesignPresets.ById("tag_detailed")!.Build();
        (detailed.WidthMm, detailed.HeightMm).Should().Be((60, 40));
        detailed.StoreName.Enabled.Should().BeTrue("в подробном ценнике сверху название магазина из настроек");
        var promo = LabelDesignPresets.ById("tag_promo")!.Build();
        promo.Extras.Select(e => e.Kind).Should().Contain(new[] { LabelExtraKind.OldPrice, LabelExtraKind.Discount });
    }

    [Fact]
    public void OldPriceTagTemplate_MovesToMyTemplates_Once_FileKept()
    {
        var path = Path.Combine(AppPaths.Roaming, AppMode.DataFolderName);
        Directory.CreateDirectory(path);
        var file = Path.Combine(path, "price-tag-template.json");
        var marker = Path.Combine(path, "price-tag-template.migrated");
        var hadFile = File.Exists(file);
        var hadMarker = File.Exists(marker);
        var oldText = hadFile ? File.ReadAllText(file) : null;
        try
        {
            File.Delete(marker);
            LabelDesignLibrary.ResetForTests();
            LabelDesignLibrary.Shared.Clear();
            File.WriteAllText(file, JsonSerializer.Serialize(new LabelTemplate { WidthMm = 50, HeightMm = 30, Frame = true }));

            LabelDesignLibrary.MigrateOldPriceTagTemplate().Should().BeTrue();
            var moved = LabelDesignLibrary.Shared.Single(p => p.Name == LabelDesignLibrary.OldPriceTagName);
            (moved.Template.WidthMm, moved.Template.HeightMm, moved.Template.Frame).Should().Be((50, 30, true));
            File.Exists(file).Should().BeTrue("исходный файл не удаляется — ничего не теряется");

            LabelDesignLibrary.Delete(LabelDesignLibrary.OldPriceTagName);
            LabelDesignLibrary.MigrateOldPriceTagTemplate().Should().BeFalse("второй раз не переносится, даже если шаблон удалили");
            LabelDesignLibrary.Shared.Should().BeEmpty();
        }
        finally
        {
            if (hadFile)
                File.WriteAllText(file, oldText!);
            else
                File.Delete(file);
            if (!hadMarker)
                File.Delete(marker);
        }
    }
}
