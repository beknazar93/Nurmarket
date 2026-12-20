using System.Text.RegularExpressions;
using FluentAssertions;

namespace NurMarketKassa.Tests.Ui;

/// <summary>2026-12-07 (волна B, аудит 06.12 п. 11): храповик «токены темы вместо чисел». В разметке .axaml зашито много <c>CornerRadius="число"</c> и цветов <c>"#RRGGBB"</c>; массовая замена
/// рискованна (радиус карточки в сенсорной теме другой), поэтому новых зашитых значений быть не должно: радиусы — ключи App.axaml (NurRadiusSmall / NurRadiusItem / NurRadiusControl / NurRadiusCard /
/// NurRadiusTabPanel), цвета — кисти темы (BrushPanel, BrushAccent… через DynamicResource). Число — предел «как сейчас»; перевели ещё часть на токены — уменьшите и предел.</summary>
public sealed class ThemeTokensRatchetTests
{
    // 2026-12-18: главное окно кассы, оплата, меню, владелец, склад, финансы — радиусы 6/8/10/12 переведены на токены (364 → 292).
    // 07.12.2026: было 388 радиусов и 272 цвета; волна B перевела «Склад» (WarehouseWindow.axaml: 24 радиуса) на токены NurRadiusSmall / NurRadiusItem / NurRadiusTabPanel.
    // 2026-12-18 (волна 2): остальные окна, диалоги и настройки — ещё 187 радиусов на токены (292 → 105).
    private const int RadiusBaseline = 105;

    // Цвета: основная масса — сами файлы тем (AppTheme*.axaml, где кисти и объявляются), заставки и значки (SplashWindow, Marketplace); новых — не добавлять.
    private const int HexBaseline = 272;

    private static readonly Regex Radius = new(@"CornerRadius=""\s*\d", RegexOptions.Compiled);
    private static readonly Regex Hex = new(@"""#[0-9A-Fa-f]{6,8}""", RegexOptions.Compiled);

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

    private static (int Radius, int Hex, List<string> RadiusFiles, List<string> HexFiles) Count()
    {
        var folder = AppFolder();
        var radius = 0;
        var hex = 0;
        var radiusFiles = new List<string>();
        var hexFiles = new List<string>();
        if (folder is null)
            return (0, 0, radiusFiles, hexFiles);
        foreach (var file in Directory.EnumerateFiles(folder, "*.axaml", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                continue;
            var text = File.ReadAllText(file);
            var r = Radius.Matches(text).Count;
            var h = Hex.Matches(text).Count;
            radius += r;
            hex += h;
            if (r > 0)
                radiusFiles.Add($"{Path.GetFileName(file)}:{r}");
            if (h > 0)
                hexFiles.Add($"{Path.GetFileName(file)}:{h}");
        }
        return (radius, hex, radiusFiles, hexFiles);
    }

    [Fact]
    public void NoNewHardcodedCornerRadiusInAxaml()
    {
        if (AppFolder() is null)
            return; // исходников рядом нет (запуск из упакованной сборки) — проверка только в репозитории
        var c = Count();
        c.Radius.Should().BeLessThanOrEqualTo(RadiusBaseline,
            "радиусы — токены App.axaml (NurRadiusSmall / NurRadiusItem / NurRadiusControl / NurRadiusCard / NurRadiusTabPanel), а не числа в разметке. Файлы: " + string.Join(", ", c.RadiusFiles.Take(25)));
    }

    [Fact]
    public void NoNewHardcodedHexColorInAxaml()
    {
        if (AppFolder() is null)
            return;
        var c = Count();
        c.Hex.Should().BeLessThanOrEqualTo(HexBaseline,
            "цвета — кисти темы (DynamicResource BrushPanel / BrushAccent / …), а не #RRGGBB в разметке. Файлы: " + string.Join(", ", c.HexFiles.Take(25)));
    }

    [Fact]
    public void TokensExistInAppResources()
    {
        var folder = AppFolder();
        if (folder is null)
            return;
        var app = File.ReadAllText(Path.Combine(folder, "App.axaml"));
        foreach (var key in new[] { "NurRadiusSmall", "NurRadiusItem", "NurRadiusControl", "NurRadiusCard", "NurRadiusTabPanel", "NurHeightControl" })
            app.Should().Contain($"x:Key=\"{key}\"", "токен " + key + " нужен разметке «Склада» и общим стилям");
    }
}
