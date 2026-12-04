using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (задача владельца): окно «Весы» упрощено (редкое — под «Дополнительно», свёрнуто), автоотправка по умолчанию включена только у новых весов
/// и новых установок; у прежних файлов всё читается как раньше. На весы ничего не отправляется.</summary>
[Collection("UiScenarios")]
public sealed class ScalesSimpleScreenUiTests : IDisposable
{
    private readonly bool _savedOpen = UserPreferences.Instance.ScalesAdvancedOpen;
    private readonly List<string> _created = new();
    private readonly string _savedActiveId;

    public ScalesSimpleScreenUiTests()
    {
        TestHost.Ensure();
        _savedActiveId = LabelScaleStore.Active.Id;
    }

    public void Dispose()
    {
        if (LabelScaleStore.Find(_savedActiveId) is { } active)
            LabelScaleStore.Activate(active);
        foreach (var id in _created)
            LabelScaleStore.Delete(id);
        UserPreferences.Instance.ScalesAdvancedOpen = _savedOpen;
        UiShot.Pump();
    }

    /// <summary>Снимок для глаз: во временной папке nurmarket-tests/ui-actual, файлы scales-simple-*.png.</summary>
    private static void Shot(Window window, string name)
    {
        using var shot = UiShot.Render(window);
        using var image = SkiaSharp.SKImage.FromBitmap(shot);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "scales-simple-" + name + ".png"), data.ToArray());
    }

    [AvaloniaFact]
    public void NewScale_HasAutoSendOn_ButWaitsForTheFirstRealSend()
    {
        var profile = LabelScaleStore.Add();
        _created.Add(profile.Id);
        profile.AutoSend.Should().BeTrue();
        profile.AutoSendByDefault.Should().BeTrue();
        profile.Clone().AutoSendByDefault.Should().BeTrue();
        profile.PluNumbers["a"] = 1; // окно само закрепило номера — этого мало, чтобы писать на весы
        ScaleAutoSendService.Prepared(profile).Should().BeFalse();
        profile.SentPlus["a"] = new ScaleSentPlu { Plu = 1, Code = "1", Name = "Сыр" };
        ScaleAutoSendService.Prepared(profile).Should().BeTrue();

        // галочку поставил сам владелец — как раньше, достаточно закреплённых номеров
        var chosen = new LabelScaleProfile { AutoSend = true };
        chosen.PluNumbers["a"] = 1;
        ScaleAutoSendService.Prepared(chosen).Should().BeTrue();
    }

    [AvaloniaFact]
    public void OldFile_ReadsAsBefore_AndDefaultTickIsNotUsageOfScales()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var old = JsonSerializer.Deserialize<LabelScaleProfile>("""{"id":"x","name":"Весы 1","brand":"tm"}""", options)!;
        old.AutoSend.Should().BeFalse("в прежнем файле без поля — выключена");
        old.AutoSendByDefault.Should().BeFalse();
        JsonSerializer.Serialize(old, options).Should().NotContain("autoSendByDefault", "у прежних весов в файле ничего нового");

        LabelScaleStore.FileShowsConfiguredScales("""{"scales":[{"id":"x","autoSend":true,"autoSendByDefault":true}]}""")
            .Should().BeFalse("галочка по умолчанию — не признак, что весами пользовались");
        LabelScaleStore.FileShowsConfiguredScales("""{"scales":[{"id":"x","autoSend":true}]}""").Should().BeTrue();
        LabelScaleStore.FileShowsConfiguredScales("""{"scales":[{"id":"x","ip":"10.0.0.5","autoSend":true,"autoSendByDefault":true}]}""").Should().BeTrue();
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    public async Task ScalesWindow_RareControlsAreUnderMore_AndTheChoiceIsRemembered(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.ScalesAdvancedOpen = false;
        var window = new ScalesPluWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiShot.Settle(10);
            bool Visible(string name) => window.FindControl<Control>(name)!.IsEffectivelyVisible;
            foreach (var name in new[] { "SendButton", "PreflightButton", "AdvancedButton", "SearchBox", "AutoSendCheck" })
                Visible(name).Should().BeTrue(name);
            foreach (var name in new[] { "PluStartRow", "BarcodeStrip", "KeySheetButton", "SaveFileButton" })
                Visible(name).Should().BeFalse(name + " — под «Дополнительно»");
            Shot(window, $"{lang}-{width}x{height}");

            var more = window.FindControl<Button>("AdvancedButton")!;
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            UserPreferences.Instance.ScalesAdvancedOpen.Should().BeTrue("выбор запоминается");
            Visible("BarcodeStrip").Should().BeTrue();
            var brand = UserPreferences.Instance.ScaleBrand;
            if (brand is "shtrikh" or "tm")
                Visible("PluStartRow").Should().BeTrue();
            Shot(window, $"more-{lang}-{width}x{height}");

            // кнопки нижней строки не налезают друг на друга и не уезжают за край
            var buttons = new[] { "AdvancedButton", "PreflightButton", "KeySheetButton", "SaveFileButton", "SendButton" }
                .Select(n => window.FindControl<Button>(n)!).Where(b => b.IsEffectivelyVisible)
                .Select(b => (b.Name, Rect: new Avalonia.Rect(b.TranslatePoint(default, window)!.Value, b.Bounds.Size))).ToList();
            foreach (var (name, rect) in buttons)
                rect.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 1, name);
            for (var a = 0; a < buttons.Count; a++)
                for (var b = a + 1; b < buttons.Count; b++)
                    buttons[a].Rect.Deflate(1).Intersects(buttons[b].Rect.Deflate(1)).Should().BeFalse($"{buttons[a].Name} / {buttons[b].Name}");

            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(4);
            Visible("BarcodeStrip").Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
