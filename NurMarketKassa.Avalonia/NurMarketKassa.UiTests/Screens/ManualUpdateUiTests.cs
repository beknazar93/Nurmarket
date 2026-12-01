using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-29 (жалоба владельца: на Linux «Проверить обновления» писало красное «приложение запущено не из установленной копии…»): окно «Обновления» для Linux-архива и запуска без установщика —
/// «Доступна версия X. Обновление вручную…» с кнопками «Скачать» и «Как обновить» на пяти языках; кнопки в окне по умолчанию спрятаны (появляются только после проверки, нашедшей новую версию).
/// Сама проверка (разбор тега, сеть, без связи) — NurMarketKassa.Tests/Updates/ManualUpdateCheckTests.cs.</summary>
[Collection("UiScenarios")]
public sealed class ManualUpdateUiTests : IDisposable
{
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;

    public ManualUpdateUiTests() => TestHost.Ensure();

    public void Dispose() => UserPreferences.Instance.Language = _savedLanguage;

    private static string Call(string method, params object?[] args) =>
        (string)typeof(PosSettingsWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args)!;

    private static readonly AppLanguage[] All = [AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek];

    [Fact]
    public void ManualUpdateText_NamesTheVersion_AndTheManualWay_InFiveLanguages()
    {
        var seen = new HashSet<string>();
        foreach (var language in All)
        {
            UserPreferences.Instance.Language = language;
            var text = Call("ManualUpdateAvailableText", "1.17.99");
            text.Should().Contain("1.17.99");
            text.Should().NotContain("не из установленной копии", "старой ошибки больше нет");
            seen.Add(text).Should().BeTrue($"текст на {language} отличается от остальных");
        }
    }

    [Fact]
    public void HowToUpdateText_HasTheTerminalCommandFromReadme_InFiveLanguages()
    {
        var seen = new HashSet<string>();
        foreach (var language in All)
        {
            UserPreferences.Instance.Language = language;
            var text = Call("ManualUpdateHowText");
            text.Should().Contain("mkdir -p ~/nurmarket && tar -xzf nurmarket-kassa-linux-x64-*.tar.gz -C ~/nurmarket && chmod +x ~/nurmarket/NurMarketKassa.Avalonia ~/nurmarket/*.sh");
            seen.Add(text).Should().BeTrue($"текст на {language} отличается от остальных");
        }
    }

    [AvaloniaFact]
    public async Task UpdatesPage_ManualButtonsExist_AndAreHiddenUntilACheckFindsANewVersion()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var view = new UpdatesSettingsView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        UiShot.Settle(3, 30);
        try
        {
            view.ManualUpdatePanel.IsVisible.Should().BeFalse("до проверки кнопок «Скачать» и «Как обновить» нет");
            view.ManualDownloadButton.Should().NotBeNull();
            view.ManualHowButton.Should().NotBeNull();
            view.UpdateNowButton.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [Fact]
    public void Readme_Linux_SaysHowToUpdateByHand_AndNotThatThereIsNoUpdateCheck()
    {
        var readme = FindReadme();
        readme.Should().Contain("Проверить обновления").And.Contain("tar -xzf nurmarket-kassa-linux-x64-*.tar.gz -C ~/nurmarket");
        readme.Should().NotContain("обновления пока скачиваются вручную с этой страницы", "строка про автообновление обновлена");
    }

    private static string FindReadme()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "NurMarketKassa.Portable", "linux", "README-LINUX.txt");
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = dir.Parent;
        }
        throw new FileNotFoundException("README-LINUX.txt не найден рядом с решением");
    }
}
