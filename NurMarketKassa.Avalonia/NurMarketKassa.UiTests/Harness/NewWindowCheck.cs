using Avalonia.Controls;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Screens;

namespace NurMarketKassa.UiTests.Harness;

/// <summary>2026-12-04 (замечание владельца «поля форм не должны налезать», для каждого нового окна): одна проверка для новых окон — на экранах
/// 1920×1080, 1366×768, 1024×768, обычная и сенсорная тема: окно вписывается в экран, поля, кнопки и подписи не налезают друг на друга, текст не обрезан.</summary>
public static class NewWindowCheck
{
    public static readonly UiSize[] Screens = [new(1920, 1080), new(1366, 768), new(1024, 768)];

    /// <summary>Набор прогонов: каждый размер — обычная и сенсорная тема по-русски и сенсорная по-кыргызски и по-узбекски (самые длинные подписи).</summary>
    public static IEnumerable<object[]> Matrix() =>
        from s in Screens
        from v in new (UiTheme Theme, AppLanguage Lang)[] { (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz), (UiTheme.Touch, AppLanguage.Uzbek) }
        select new object[] { s.Width, s.Height, v.Theme, v.Lang };

    /// <summary>Показывает окно, как в программе на экране <paramref name="screen"/>, и проверяет раскладку. <paramref name="after"/> — дождаться данных окна.
    /// <paramref name="sized"/> — окно большое (не диалог по содержимому): растягивается до экрана.</summary>
    public static async Task Check(Func<Window> create, string name, UiTheme theme, AppLanguage lang, UiSize screen, Func<Window, Task>? after = null, bool sized = false)
    {
        var window = create();
        try
        {
            if (sized)
            {
                ModalShell.WorkingAreaForTests = new Avalonia.Size(screen.Width, screen.Height);
                ServiceFormsFitUiTests.ApplyKassaScreenLimits(window, screen);
                window.Width = Math.Min(screen.Width - 16, double.IsNaN(window.Width) ? screen.Width - 16 : window.Width);
                window.Height = screen.Height - 16;
            }
            ServiceFormsFitUiTests.ShowLikeInApp(window, screen);
            if (after is not null)
            {
                await after(window);
                UiShot.Settle(6, 30);
                ServiceFormsFitUiTests.ApplyKassaScreenLimits(window, screen);
                UiShot.Settle(4);
            }
            var code = lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };
            var tag = $"{name}-{code}-{theme}-{screen}";
            ServiceFormsFitUiTests.Save(window, $"new1204-{tag}.png"); // снимок для глаз: %TEMP%\nurmarket-tests\ui-actual
            var problems = ServiceFormsFitUiTests.FitProblems(window, screen, formButtons: false);
            problems.AddRange(FormFieldsOverlapUiTests.FindViolations(window, name).Select(v => v.Key + " — " + v.Detail));
            problems.AddRange(OverlapProbe.Find(window));
            problems.AddRange(TextClipChecker.Find(window, name, code).Select(v => v.Detail));
            problems.Should().BeEmpty($"{tag}: нет обрезания и налезания\n  " + string.Join("\n  ", problems));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            ModalShell.WorkingAreaForTests = null;
        }
    }
}
