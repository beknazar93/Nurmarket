using System.Text.RegularExpressions;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-13 (Д-8, согласие владельца 13.11): единая шкала размеров. Статическая проверка ОБЩИХ стилей программы: размер шрифта, радиус и
/// высота элемента задаются ключами шкалы (NurFont*, NurRadius*, NurHeight* из App.axaml), а не числами. Разрешённые исключения перечислены ниже
/// с причиной. Файлы окон сюда добавляются по мере перевода на шкалу.</summary>
public sealed class ScaleTokensStaticTests
{
    /// <summary>Общие стили, уже переведённые на шкалу (пути от папки проекта приложения).</summary>
    private static readonly string[] Files =
    [
        "App.axaml",
        "Themes/AppControlStyles.axaml",
        "Views.axaml/Dialogs/PosDialogStyles.axaml",
    ];

    /// <summary>Исключения: «файл|строка содержит» — причина.</summary>
    private static readonly string[] Allowed =
    [
        // «таблетка»: радиус равен половине высоты чипа, это форма, а не шаг шкалы
        "PosDialogStyles.axaml|Property=\"CornerRadius\" Value=\"22\"",
        "PosDialogStyles.axaml|CornerRadius=\"25\"",
        // 2026-11-27: размер ползунка (кружок 32 px, цель касания — строка 44 по ключу) и переключатель не ниже 40 px (проход DesignAuditUiTests) — промежуточных значений в шкале нет
        "AppControlStyles.axaml|Property=\"Height\" Value=\"32\"",
        "AppControlStyles.axaml|Property=\"MinHeight\" Value=\"40\"",
    ];

    private static readonly Regex Number = new(
        "(FontSize=\"[0-9.]+\")|(Property=\"FontSize\" Value=\"[0-9.]+\")|(CornerRadius=\"[0-9.,]+\")|(Property=\"CornerRadius\" Value=\"[0-9.,]+\")|(Property=\"(Min)?Height\" Value=\"[0-9.]+\")",
        RegexOptions.Compiled);

    private static string AppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "App.axaml");
            if (File.Exists(candidate))
                return Path.GetDirectoryName(candidate)!;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Не найдена папка проекта приложения (App.axaml).");
    }

    [Fact]
    public void SharedStyles_UseScaleKeys_NotNumbers()
    {
        var root = AppDir();
        var problems = new List<string>();
        foreach (var rel in Files)
        {
            var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match m in Number.Matches(lines[i]))
                {
                    var file = Path.GetFileName(rel);
                    if (Allowed.Any(a => a.StartsWith(file + "|", StringComparison.Ordinal) && lines[i].Contains(a[(file.Length + 1)..], StringComparison.Ordinal)))
                        continue;
                    problems.Add($"{rel}:{i + 1}: {m.Value} — число вне шкалы, нужен ключ NurFont* / NurRadius* / NurHeight*");
                }
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Scale_HasFewSteps()
    {
        var app = File.ReadAllText(Path.Combine(AppDir(), "App.axaml"));
        // 2026-12-24 (аудит №8): шрифтов 13 — к основным 5 (Caption 12,5 / Body 14 / Subtitle 16 / Title 20 / Display 26) аудит №4 (23.12) добавил 8 ключей главного экрана кассы
        // (Micro 12, Small 13, Line 15, Amount 18, TotalCompact 28, Total 32, Glyph 34, TotalLarge 40) — ровно те числа, что стояли в разметке. Новый шаг — только с решением владельца.
        // 2026-12-25: 17 — без новых размеров на экране: Heading 22 и StatusGlyph 58 (аудит кассы №13) — числа, что уже стояли в окне «Статус оплаты»;
        // PayPhoneLabel 13 и PayPhoneAmount 18 (1.18.15) — кнопка оплаты на телефоне, AccentThemeService пересчитывает их под тему (значения = Small и Amount).
        Assert.Equal(17, Regex.Matches(app, "x:Key=\"NurFont[A-Za-z]+\"").Count);
        // 2026-12-18: радиусов 5 (решение владельца): Small 6, Item 8, Control 10, Card 12 и TabPanel (0,14,14,14) — Item и TabPanel добавлены 07.12
        Assert.Equal(5, Regex.Matches(app, "x:Key=\"NurRadius[A-Za-z]+\"").Count);
        // 2026-12-25: высот 4 — к Compact 36 / Control 44 / Large 52 добавлена NurHeightPayPhone (1.18.15, кнопка оплаты на телефоне, = Large 52, тема пересчитывает).
        Assert.Equal(4, Regex.Matches(app, "x:Key=\"NurHeight[A-Za-z]+\"").Count);
    }
}
