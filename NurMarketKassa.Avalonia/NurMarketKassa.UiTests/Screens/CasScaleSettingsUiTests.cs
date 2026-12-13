using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Core.Application;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-13: окно «Настройки весов CAS» (CL5000J/CL3000 по сети, остальные CL — файл для CL-Works): первая вкладка «Быстрая настройка» в три шага, «Штрих-код» третья,
/// вкладок 4–5, акцентная кнопка на первой вкладке одна (nur-primary), текст не обрезан на 1024×600 и 1366×768 (ru, ky; светлая и тёмная тема), для обеих групп моделей.
/// На весы тест ничего не шлёт: адрес пустой, кнопки не нажимаются. Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual\cas-{модель}-tab{номер}-{тема}-{язык}-{ширина}x{высота}.png.</summary>
[Collection("UiScenarios")]
public sealed class CasScaleSettingsUiTests
{
    private static readonly string[] Forbidden = ["порт", "TCP", "UDP", ".txp", "ping", "PLU №"];

    public static IEnumerable<object[]> Matrix() =>
        from model in new[] { CasScaleSettings.ModelCl5000J, CasScaleSettings.ModelCl5500 }
        from size in new (int W, int H)[] { (1024, 600), (1366, 768) }
        from theme in new[] { UiTheme.Light, UiTheme.Dark }
        from lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz }
        select new object[] { model, size.W, size.H, theme, lang };

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task QuickSetupFirst_BarcodeThird_FitsScreen(string model, int width, int height, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        CasScaleSettings.Save(new CasScaleSettings { Ip = "", Model = model });
        var window = new CasScaleSettingsWindow();
        var failures = new List<string>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiShot.Settle(8);
            var tag = $"{model} {width}x{height} {theme} {lang}";
            var langCode = lang == AppLanguage.Kyrgyz ? "ky" : "ru";
            var tabs = window.FindControl<TabControl>("Tabs")!;
            var count = tabs.ItemCount;
            for (var i = 0; i < count; i++)
            {
                tabs.SelectedIndex = i;
                UiShot.Settle(8);
                using (var shot = UiShot.Render(window))
                using (var image = SKImage.FromBitmap(shot))
                using (var data = image.Encode(SKEncodedImageFormat.Png, 90))
                {
                    var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(Path.Combine(dir, $"cas-{model}-tab{i}-{theme.ToString().ToLowerInvariant()}-{langCode}-{width}x{height}.png"), data.ToArray());
                }

                var clipped = TextClipChecker.Find(window, $"cas-{model}-tab{i}", langCode);
                if (clipped.Count > 0)
                    failures.Add($"текст обрезан ({tag}, вкладка {i}): " + string.Join("; ", clipped.Select(v => v.Detail)));

                if (i == 0)
                {
                    var text = UiDrive.AllText(window);
                    foreach (var word in Forbidden)
                        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![\p{L}])" + System.Text.RegularExpressions.Regex.Escape(word), System.Text.RegularExpressions.RegexOptions.IgnoreCase)) // 2026-11-19: слово целиком — «Импорт» (CL-Works) не «порт"
                            failures.Add($"на первом экране техническое слово «{word}» ({tag})");
                    foreach (var step in new[] { "1.", "2.", "3." })
                        if (!text.Contains(step, StringComparison.Ordinal))
                            failures.Add($"нет шага «{step}» ({tag})");
                    var primary = window.GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible && b.Classes.Contains("nur-primary"));
                    if (primary != 1)
                        failures.Add($"акцентных кнопок на первой вкладке {primary}, нужна одна ({tag})");
                }
            }

            if (count is < 4 or > 5)
                failures.Add($"вкладок {count}, нужно 4–5 ({tag})");
            failures.Should().BeEmpty(string.Join(" | ", failures));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task BarcodeTab_IsThird_AndShowBarcodeTabSelectsIt()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        CasScaleSettings.Save(new CasScaleSettings { Ip = "", Model = CasScaleSettings.ModelCl5000J });
        var window = new CasScaleSettingsWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            window.ShowBarcodeTab();
            UiShot.Settle(8);
            var tabs = window.FindControl<TabControl>("Tabs")!;
            tabs.SelectedIndex.Should().Be(2, "«Штрих-код» — третья вкладка");
            ((tabs.SelectedItem as TabItem)?.Header?.ToString() ?? "").Should().Contain("Штрих-код");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ 2026-12-12: «Отдел на весах»

    public static IEnumerable<object[]> DepartmentMatrix() =>
        from lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }
        from size in new (int W, int H)[] { (1024, 600), (1366, 768) }
        from theme in new[] { UiTheme.Light, UiTheme.Touch }
        select new object[] { lang, size.W, size.H, theme };

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.English => "en", AppLanguage.Turkish => "tr", AppLanguage.Uzbek => "uz", _ => "ru" };

    private static string DepartmentLabel(AppLanguage lang) => lang switch
    {
        AppLanguage.Kyrgyz => "Таразадагы бөлүм",
        AppLanguage.English => "Department on the scale",
        AppLanguage.Turkish => "Tartıdaki reyon",
        AppLanguage.Uzbek => "Tarozidagi bo‘lim",
        _ => "Отдел на весах",
    };

    /// <summary>Поле «Отдел на весах» есть на вкладке «Загрузка товаров» на 5 языках, подпись и подсказка видны, поля и подписи не налезают и не обрезаны; на вкладке «Штрих-код» при отделе не равном префиксу — предупреждение, тоже без налезания.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(DepartmentMatrix))]
    public async Task DepartmentField_Visible_NotOverlapping_FiveLanguages(AppLanguage lang, int width, int height, UiTheme theme)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var savedConfig = UserPreferences.Instance.CasScaleConfig;
        CasScaleSettings.Save(new CasScaleSettings { Ip = "", Model = CasScaleSettings.ModelCl5000J, BarcodePrefix = 25, Department = 1 });
        var window = new CasScaleSettingsWindow();
        var failures = new List<string>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiShot.Settle(8);
            var tabs = window.FindControl<TabControl>("Tabs")!;
            var tag = $"{width}x{height} {theme} {lang}";

            tabs.SelectedIndex = 1;
            UiShot.Settle(8);
            var text = UiDrive.AllText(window);
            if (!text.Contains(DepartmentLabel(lang), StringComparison.Ordinal))
                failures.Add($"нет подписи «{DepartmentLabel(lang)}» ({tag})");
            var field = window.GetVisualDescendants().OfType<NumericUpDown>().FirstOrDefault(n => n.Minimum == CasScaleSettings.DepartmentMin && n.Maximum == CasScaleSettings.DepartmentMax);
            if (field is null || !field.IsEffectivelyVisible)
                failures.Add($"поле «Отдел на весах» не видно ({tag})");
            else if (field.Value != 1)
                failures.Add($"в поле {field.Value}, ожидалось 1 ({tag})");
            failures.AddRange(OverlapProbe.Find(window).Select(v => $"налезание, вкладка 1 ({tag}): {v}"));
            failures.AddRange(FormFieldsOverlapUiTests.FindViolations(window, "cas-department-tab1").Select(v => $"поля формы, вкладка 1 ({tag}): {v.Key} — {v.Detail}"));
            failures.AddRange(TextClipChecker.Find(window, "cas-department-tab1", Code(lang)).Select(v => $"обрезано, вкладка 1 ({tag}): {v.Detail}"));

            tabs.SelectedIndex = 2;
            UiShot.Settle(8);
            var warn = window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(b => b.IsEffectivelyVisible && (b.Text ?? "").StartsWith("⚠", StringComparison.Ordinal) && (b.Text ?? "").Contains("DD", StringComparison.Ordinal));
            if (warn is null)
                failures.Add($"на вкладке «Штрих-код» нет предупреждения «отдел ≠ префикс» ({tag})");
            failures.AddRange(OverlapProbe.Find(window).Select(v => $"налезание, вкладка 2 ({tag}): {v}"));
            failures.AddRange(FormFieldsOverlapUiTests.FindViolations(window, "cas-department-tab2").Select(v => $"поля формы, вкладка 2 ({tag}): {v.Key} — {v.Detail}"));
            failures.AddRange(TextClipChecker.Find(window, "cas-department-tab2", Code(lang)).Select(v => $"обрезано, вкладка 2 ({tag}): {v.Detail}"));
            failures.Should().BeEmpty(string.Join(" | ", failures));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            UserPreferences.Instance.CasScaleConfig = savedConfig;
        }
    }

    /// <summary>Кнопка «Поставить N» появляется, только когда отдел, прочитанный с весов, не равен настройке; нажатие вписывает N в поле и сохраняет. Весам тест ничего не шлёт: отдел «прочитан» подставой.</summary>
    [AvaloniaFact]
    public async Task SetDepartmentButton_AppearsOnMismatch_AndFillsTheField()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var savedConfig = UserPreferences.Instance.CasScaleConfig;
        CasScaleSettings.Save(new CasScaleSettings { Ip = "", Model = CasScaleSettings.ModelCl5000J, BarcodePrefix = 20, Department = 20 });
        var window = new CasScaleSettingsWindow();
        var scaleUi = typeof(CasScaleSettingsWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi")!;
        var lastDept = scaleUi.GetProperty("LastCasScaleDepartment", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var update = typeof(CasScaleSettingsWindow).GetMethod("UpdateDepartmentFix", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var apply = typeof(CasScaleSettingsWindow).GetMethod("ApplyScaleDepartment", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var fixField = typeof(CasScaleSettingsWindow).GetField("_deptFix", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(8);
            var button = (Button)fixField.GetValue(window)!;
            button.IsVisible.Should().BeFalse("до проверки связи кнопки нет");

            lastDept.GetSetMethod(true)!.Invoke(null, [(int?)1]);
            update.Invoke(window, null);
            button.IsVisible.Should().BeTrue("на весах отдел 1, в настройке 20");
            (button.Content?.ToString() ?? "").Should().Be("Поставить 1");

            apply.Invoke(window, null);
            button.IsVisible.Should().BeFalse();
            CasScaleSettings.Current.Department.Should().Be(1);
            window.FindControl<TabControl>("Tabs")!.SelectedIndex = 1; // поле «Отдел на весах» — на вкладке «Загрузка товаров»
            UiShot.Settle(8);
            var field = window.GetVisualDescendants().OfType<NumericUpDown>().First(n => n.Minimum == CasScaleSettings.DepartmentMin && n.Maximum == CasScaleSettings.DepartmentMax);
            field.Value.Should().Be(1);

            lastDept.GetSetMethod(true)!.Invoke(null, [(int?)1]);
            update.Invoke(window, null);
            button.IsVisible.Should().BeFalse("отдел на весах совпал с настройкой — предупреждения нет");
        }
        finally
        {
            lastDept.GetSetMethod(true)!.Invoke(null, [null]);
            window.Close();
            UiShot.Pump();
            UserPreferences.Instance.CasScaleConfig = savedConfig;
        }
    }
}
