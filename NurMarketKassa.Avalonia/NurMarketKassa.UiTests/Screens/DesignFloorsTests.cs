using System.Text.RegularExpressions;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Snapshots;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (оценка «Дизайн» 7,2 → 8,5, аудит «10 из 10»: Д-02 кегль меньше 12, Д-05 контраст): два «пола», которые не должны проседать снова.
/// (1) Кегль надписи в коде и разметке — не меньше 12 (в редакторе тем — своя шкала, исключён). Мелкие подписи 10–11,5 были источником «не читается»
/// на 1024×600; новые экраны их тихо возвращали (WarehouseWindow, ценники, табель).
/// (2) Каждая встроенная тема в светлом и тёмном варианте проходит ту же проверку читаемости, что и «своя» тема (AccentThemeService.CheckContrast):
/// текст и второстепенный текст на панели и фоне окна, текст на акценте, цена на плитке — не ниже 4,5:1. Раньше контраст проверялся только в трёх темах
/// (светлая / тёмная / сенсорная) из двенадцати.</summary>
public sealed class DesignFloorsTests
{
    private static string AppDir => Path.GetFullPath(Path.Combine(PngSnapshot.BaselineDir, "..", "..", "..", "NurMarketKassa.Avalonia"));

    private static readonly Regex SmallFont = new(
        @"FontSize(?:\s*=\s*|="")(?:[0-9]|10|11)(?:\.\d+)?(?=[""\s;,)])", RegexOptions.Compiled);

    [Fact]
    public void FontSize_InCodeAndMarkup_IsAtLeast12()
    {
        Directory.Exists(AppDir).Should().BeTrue("папка приложения рядом с тестами");
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(AppDir, "*.*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(AppDir, file).Replace(Path.DirectorySeparatorChar, '/');
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal)
                || rel.Contains("ThemeEditorWindow", StringComparison.Ordinal))
                continue;
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
                continue;
            var n = 0;
            foreach (var raw in File.ReadLines(file))
            {
                n++;
                var line = raw.TrimStart();
                if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("<!--", StringComparison.Ordinal))
                    continue;
                // Настройка шаблона ценника (Active.FontSize = 0 — «авто») — не кегль интерфейса.
                if (line.Contains(".Active.FontSize", StringComparison.Ordinal))
                    continue;
                if (SmallFont.IsMatch(line))
                    found.Add($"{rel}:{n}");
            }
        }
        found.Should().BeEmpty("кегль надписей — не меньше 12 (мелкий шрифт не читается на 1024×600)");
    }

    public static IEnumerable<object[]> Themes() =>
        AccentThemeService.AvailableThemes.Select(t => new object[] { t.Id });

    [Theory]
    [MemberData(nameof(Themes))]
    public void BuiltInTheme_IsReadable_InLightAndDark(string themeId)
    {
        var issues = AccentThemeService.CheckContrastBoth(new CustomThemeDefinition { BaseThemeId = themeId });
        issues.Select(i => $"{(i.Dark ? "тёмная" : "светлая")}: {i.What} {i.Ratio:0.00}:1 (нужно {i.Min})")
            .Should().BeEmpty($"тема «{themeId}» читается по WCAG AA");
    }
}
