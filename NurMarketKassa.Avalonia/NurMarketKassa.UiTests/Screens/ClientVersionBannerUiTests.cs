using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-17 («Ваша касса устарела»): полоса «Вышла новая версия X» — пусто → полосы нет; новее → текст на 5 языках и кнопки; «Обновить» и «×»; на 1024×640 текст и кнопки не налезают друг на друга
/// и не уходят за край; шрифт — токен темы (ThemedText), число в коде не добавлено.</summary>
[Collection("UiScenarios")]
public sealed class ClientVersionBannerUiTests
{
    private static (Window Window, ClientVersionBanner Banner, string Dir) Make(AppLanguage lang)
    {
        var dir = Path.Combine(Path.GetTempPath(), "nm-cvbanner-" + Guid.NewGuid().ToString("N")[..8]);
        ClientVersions.ResetForTests(dir);
        ClientVersions.CurrentVersion = () => "1.18.11";
        UiShot.Setup(UiTheme.Light, lang);
        var banner = new ClientVersionBanner { CanUpdateForTests = true };
        var window = new Window { Content = new StackPanel { Children = { new TextBox { Name = "ScannerBox" }, banner } } };
        return (window, banner, dir);
    }

    private static void Cleanup(string dir)
    {
        ClientVersions.ResetForTests();
        try { Directory.Delete(dir, true); } catch { /* временная папка теста */ }
    }

    [AvaloniaFact]
    public void EmptyFromServer_NoBanner()
    {
        var (window, banner, dir) = Make(AppLanguage.Russian);
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 640));
            banner.Refresh();
            banner.IsVisible.Should().BeFalse();
            ClientVersions.SetForTests("1.18.11");
            banner.Refresh();
            banner.IsVisible.Should().BeFalse("версия та же");
            ClientVersions.SetForTests("1.18.9");
            banner.Refresh();
            banner.IsVisible.Should().BeFalse("сервер отстаёт");
        }
        finally { window.Close(); UiShot.Pump(); Cleanup(dir); }
    }

    [AvaloniaFact]
    public void Newer_ShowsText_UpdateAndClose()
    {
        var (window, banner, dir) = Make(AppLanguage.Russian);
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 640));
            ClientVersions.SetForTests("1.18.12");
            banner.Refresh();
            UiShot.Settle();
            banner.IsVisible.Should().BeTrue();
            banner.MessageText.Should().Be("Вышла новая версия 1.18.12. Обновите кассу.");
            banner.UpdateButton.IsVisible.Should().BeTrue();

            var updates = 0;
            banner.UpdateAction = _ => updates++;
            UiDrive.Click(window, banner.UpdateButton);
            updates.Should().Be(1);
            banner.IsVisible.Should().BeTrue("«Обновить» полосу не прячет — её уберёт сама новая версия");

            UiDrive.Click(window, banner.CloseButton);
            UiShot.Pump();
            banner.IsVisible.Should().BeFalse("«×» — скрыто на 24 ч");
            ClientVersions.VersionToShow().Should().BeNull();
        }
        finally { window.Close(); UiShot.Pump(); Cleanup(dir); }
    }

    [AvaloniaFact]
    public void NoInPlaceUpdate_ShowsSiteTextWithoutButton()
    {
        var (window, banner, dir) = Make(AppLanguage.Russian);
        try
        {
            banner.CanUpdateForTests = false;
            using var _ = UiShot.Render(window, new UiSize(1024, 640));
            ClientVersions.SetForTests("1.18.12");
            banner.Refresh();
            UiShot.Settle();
            banner.IsVisible.Should().BeTrue();
            banner.MessageText.Should().Be("Вышла новая версия 1.18.12. Скачайте её с сайта nurcrm.kg.");
            banner.UpdateButton.IsVisible.Should().BeFalse("на Linux и Android автообновления нет");
            banner.CloseButton.IsVisible.Should().BeTrue();
        }
        finally { window.Close(); UiShot.Pump(); Cleanup(dir); }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, 1024, 640)]
    [InlineData(AppLanguage.Kyrgyz, 1024, 640)]
    [InlineData(AppLanguage.Russian, 800, 600)]
    [InlineData(AppLanguage.Kyrgyz, 480, 800)]
    public void Layout_TextAndButtonsDoNotOverlap_AndStayInsideWindow(AppLanguage lang, int w, int h)
    {
        var (window, banner, dir) = Make(lang);
        try
        {
            ClientVersions.SetForTests("1.18.12");
            using (UiShot.Render(window, new UiSize(w, h))) { }
            banner.Refresh();
            UiShot.Settle(3);
            banner.IsVisible.Should().BeTrue();

            var found = OverlapProbe.Find(window);
            found.Should().BeEmpty($"текст и кнопки полосы не налезают друг на друга ({lang}, {w}×{h}):\n" + string.Join("\n", found));
            TextClipChecker.Find(window, "ClientVersionBanner", lang.ToString()).Should().BeEmpty("текст не обрезан");

            foreach (var b in new[] { banner.UpdateButton, banner.CloseButton })
            {
                var tl = b.TranslatePoint(default, window) ?? default;
                (tl.X + b.Bounds.Width).Should().BeLessThanOrEqualTo(window.Bounds.Width, $"кнопка «{b.Content}» целиком в окне");
                b.Bounds.Height.Should().BeGreaterThanOrEqualTo(40, "касание пальцем");
            }
            banner.Bounds.Height.Should().BeLessThan(110, "полоса ненавязчивая");

            // шрифт текста — из шкалы темы (привязка), не зашитое число
            var text = banner.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == banner.MessageText);
            text.GetType().Name.Should().Be("ThemedText");
        }
        finally { window.Close(); UiShot.Pump(); Cleanup(dir); }
    }
}
