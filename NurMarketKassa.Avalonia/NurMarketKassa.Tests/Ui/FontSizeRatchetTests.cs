using System.Text.RegularExpressions;
using FluentAssertions;

namespace NurMarketKassa.Tests.Ui;

/// <summary>2026-12-16 (аудит 16.12, «Дизайн 8,6 → 9», п. 1): храповик «размер шрифта — токен темы, а не число». В окнах, построенных на C#, размеры задавали числами (<c>FontSize = 13</c>);
/// такой текст не следует за шкалой темы (App.axaml: NurFontCaption 12,5 / NurFontBody 14 / NurFontSubtitle 16 / NurFontTitle 20 / NurFontDisplay 26). Новых чисел быть не должно: берите
/// <c>new ThemedText("NurFontBody") { … }</c> (или <c>FontFromScale</c>) вместо <c>new TextBlock { FontSize = 14 }</c>. Число — предел «как сейчас»; перевели ещё часть на токены — уменьшите и предел.
/// Считается проект NurMarketKassa.Avalonia (*.cs без obj и bin), строки-комментарии не считаются.</summary>
public sealed class FontSizeRatchetTests
{
    // 16.12.2026: было 1884 (замена по токену с тем же значением: окно «Принять оплату долга», приём туш, раскладка «Раздельный», простая касса, меню ☰ — 17 мест); осталось 1867.
    // 2026-12-19 (волна 2): было 1867; замена по токену с тем же значением (12,5/14/16/20/26 → ThemedText) в окнах владельца, закупок, склада, настроек и диалогах — 518 мест; осталось 1347.
    // 2026-12-19 (аудит программы владельца, п. 2): «Инвестиции», «Акции» и карточки «Сводки» — размеры на токены (ThemedText / TokenFor); было 1347 (прочие правки той же волны — тоже вниз); осталось 1314.
    // 2026-12-24 (аудит владельца №9, п. 6): «Долги» — размеры на ресурсы темы (−10); вместе с прочими правками рабочей копии осталось 1232.
    // 2026-12-24 (аудит кассы №9, Д-1): окна кассира «Количество», «Вариант товара», «Принять оплату долга», «Обмен» — размеры на токены темы; вместе с прочими правками рабочей копии осталось 1197.
    // 2026-12-24 (аудит кассы №13, Д-8): чипы причин возврата — на ключ темы; вместе с прочими правками рабочей копии осталось 1177.
    private const int Baseline = 1177;

    private static readonly Regex NumberFontSize = new(@"\bFontSize\s*=\s*\d", RegexOptions.Compiled);

    private static string? AppFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var app = Path.Combine(dir.FullName, "NurMarketKassa.Avalonia");
            if (Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Infrastructure")) && Directory.Exists(app))
                return app;
            dir = dir.Parent;
        }
        return null;
    }

    private static (int Count, List<string> Top) Count()
    {
        var folder = AppFolder();
        if (folder is null)
            return (0, new List<string>());
        var total = 0;
        var perFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                continue;
            foreach (var line in File.ReadLines(file))
            {
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                    continue;
                var hits = NumberFontSize.Matches(line).Count;
                if (hits == 0)
                    continue;
                total += hits;
                perFile[Path.GetFileName(file)] = perFile.GetValueOrDefault(Path.GetFileName(file)) + hits;
            }
        }
        return (total, perFile.OrderByDescending(p => p.Value).Take(8).Select(p => $"{p.Key} ({p.Value})").ToList());
    }

    [Fact]
    public void NoNewNumericFontSizeInCode()
    {
        if (AppFolder() is null)
            return; // исходников рядом нет (запуск из упакованной сборки) — проверка только в репозитории
        var (count, top) = Count();
        count.Should().BeLessThanOrEqualTo(Baseline,
            "новый «FontSize = число» в коде окна не следует за шкалой темы: берите new ThemedText(\"NurFontBody\") { … } (токены NurFontCaption/Body/Subtitle/Title/Display в App.axaml). Больше всего в: " + string.Join(", ", top));
    }

    [Fact]
    public void Pattern_CatchesTheKnownForms()
    {
        NumberFontSize.IsMatch("var t = new TextBlock { Text = x, FontSize = 13, TextWrapping = TextWrapping.Wrap };").Should().BeTrue();
        NumberFontSize.IsMatch("        _note.FontSize = 12.5;").Should().BeTrue();
        NumberFontSize.IsMatch("var t = new ThemedText(\"NurFontBody\") { Text = x };").Should().BeFalse("токен темы");
        NumberFontSize.IsMatch("target.Bind(TextBlock.FontSizeProperty, res);").Should().BeFalse("привязка");
        NumberFontSize.IsMatch("FontSize = skin.FontSize,").Should().BeFalse("значение не число");
    }

    [Fact]
    public void CurrentCount_IsKnown()
    {
        if (AppFolder() is null)
            return;
        Count().Count.Should().BeGreaterThan(0, "счётчик работает");
    }
}
