using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Devices;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-25 (упрощение программы владельца, волна 2, сравнение с UMAG): плитка «Кассы» в «Сводке», кнопка «?» над разделами.
/// Снимки для глаз (не эталоны): %TEMP%\nurmarket-tests\ui-actual\owner-ux2-*.png.</summary>
[Collection("UiScenarios")]
public sealed class OwnerUx2Wave2UiTests : IDisposable
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;

    // 2026-12-26 (аудит владельца, п. 1): время связи — относительно «сейчас»: «старая версия» считается только у касс, бывших на связи за 7 дней.
    private static readonly string Seen1h = DateTimeOffset.UtcNow.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
    private static readonly string Seen30s = DateTimeOffset.UtcNow.AddSeconds(-30).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string Devices = $$"""
        {"count":3,"results":[
        {"device_key":"kOLD0000aaaa","kind":"kassa","name":"Касса у входа","app_version":"1.0.1","cashbox":"c2","cashbox_name":"Касса №2","user":"Айгуль","last_seen_at":"{{Seen1h}}","online":false},
        {"device_key":"kNEW0000bbbb","kind":"kassa","name":"DESKTOP-KASSA1","app_version":"99.0.0","cashbox":"c1","cashbox_name":"Касса №1","user":"Бакыт","last_seen_at":"{{Seen30s}}","online":true},
        {"device_key":"kNEW0000cccc","kind":"kassa","name":"DESKTOP-KASSA2","app_version":"99.0.0","cashbox":"c3","cashbox_name":"Касса №3","user":"Бакыт","last_seen_at":"{{Seen30s}}","online":true}]}
        """;

    public OwnerUx2Wave2UiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        ScreenProfile.ScreenForTests = null;
    }

    private static void Save(Window w, string name)
    {
        using var shot = UiShot.Render(w);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, $"owner-ux2-{name}.png"), data.ToArray());
    }

    private async Task<OwnerShellWindow> OpenShellAsync(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        UiFake.Server.Json("GET", "/api/users/company/devices/", 200, Devices);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        IsOwnerProp.SetValue(null, true);
        ScreenProfile.ScreenForTests = new Size(w, h);
        var shell = new OwnerShellWindow { Width = w, Height = h };
        shell.MinWidth = Math.Min(shell.MinWidth, w);
        shell.MinHeight = Math.Min(shell.MinHeight, h);
        shell.Show();
        UiShot.Settle(4, 30);
        return shell;
    }

    private static T Field<T>(OwnerShellWindow shell, string name) => (T)typeof(OwnerShellWindow).GetField(name, Flags)!.GetValue(shell)!;

    private static Window? Open(OwnerShellWindow shell, string key, Func<Window> create)
    {
        Window? section = null;
        typeof(OwnerShellWindow).GetMethod("OpenSection", Flags, null, [typeof(string), typeof(Func<Window>)], null)!
            .Invoke(shell, [key, (Func<Window>)(() => section = create())]);
        UiShot.Settle(8, 30);
        return section;
    }

    private static List<string> Texts(Control c) => c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Where(t => t.Length > 0).ToList();

    // ------------------------------------------------------------------ п. 1: плитка «Кассы»

    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Overview_DevicesCard_OnlineOutdated_OpensSection(int w, int h, UiTheme theme, AppLanguage lang)
    {
        var shell = await OpenShellAsync(w, h, theme, lang);
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            var task = (Task)typeof(OwnerShellWindow).GetMethod("RefreshDevicesCardAsync", Flags)!.Invoke(shell, [true])!;
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!task.IsCompleted && DateTime.UtcNow < until)
            {
                await Task.Delay(25);
                UiShot.Pump();
            }
            UiShot.Settle(6, 30);
            var card = Field<Border>(shell, "DevicesCard");
            card.IsVisible.Should().BeTrue(tag);
            var texts = Texts(card);
            texts.Should().Contain(Tr.T("На связи: 2 из 3", "Байланышта: 3 ичинен 2", "Online: 2 of 3", "Bağlı: 3 kasadan 2", "Aloqada: 3 tadan 2"), tag);
            texts.Should().Contain(Tr.T("Старая версия: 1 — обновите", "Эски версия: 1 — жаңыртыңыз", "Old version: 1 — update", "Eski sürüm: 1 — güncelleyin", "Eski versiya: 1 — yangilang"), tag);
            // 2026-12-26 (аудит владельца, п. 9): на узкой «Сводке» плитка уходит под график — проблема касс строкой в «Требует внимания»; на широкой не дублируется.
            var stacked = Field<Grid>(shell, "OverviewRow2").ColumnDefinitions.Count <= 1;
            if (w <= 1024)
                stacked.Should().BeTrue("на 1024 «Сводка» в столбик " + tag);
            var attention = Texts(Field<StackPanel>(shell, "AttentionList"));
            var devicesLine = Tr.T("Кассы со старой версией: 1", "Эски версиядагы кассалар: 1", "Tills on an old version: 1", "Eski sürümdeki kasalar: 1", "Eski versiyadagi kassalar: 1");
            if (stacked)
                attention.Should().Contain(devicesLine, tag);
            else
                attention.Should().NotContain(devicesLine, tag);
            // Плитка целиком в колонке «Сводки»: ничего не вылезает за правый край окна.
            var right = card.TranslatePoint(new Point(card.Bounds.Width, 0), shell)!.Value.X;
            right.Should().BeLessThanOrEqualTo(w + 1, tag);
            card.BringIntoView();
            UiShot.Settle(4, 30);
            Save(shell, "devices-card-" + tag);

            // Нажатие «Подробно» — раздел «Кассы магазина».
            var link = card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DevicesLink");
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(8, 30);
            shell.OwnedWindows.OfType<ShopDevicesWindow>().Should().ContainSingle(tag);

            // 403 — плитки нет.
            shell.RenderDevicesCard(ShopDevicesResult.Of(ShopDevicesStatus.Forbidden));
            card.IsVisible.Should().BeFalse("нет прав — плитка скрыта");
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Overview_DevicesCard_Hidden_On404_And_KeepsNumbersOnNetworkError()
    {
        var shell = await OpenShellAsync(1366, 768, UiTheme.Light, AppLanguage.Russian);
        try
        {
            var card = Field<Border>(shell, "DevicesCard");
            shell.RenderDevicesCard(ShopDevicesResult.Of(ShopDevicesStatus.Failed));
            card.IsVisible.Should().BeFalse("сбой связи до первых цифр — пустую плитку не показываем");
            var list = ShopDevicesApi.Parse(System.Text.Json.JsonDocument.Parse(Devices).RootElement);
            shell.RenderDevicesCard(new ShopDevicesResult(ShopDevicesStatus.Ok, list));
            card.IsVisible.Should().BeTrue();
            Texts(card).Should().Contain("Старая версия: 1 — обновите");
            shell.RenderDevicesCard(ShopDevicesResult.Of(ShopDevicesStatus.Failed));
            card.IsVisible.Should().BeTrue("сбой связи — прежние цифры остаются");
            shell.RenderDevicesCard(new ShopDevicesResult(ShopDevicesStatus.Ok, list.Where(d => d.Online).ToList()));
            Texts(card).Should().Contain("Все на последней версии");
            shell.RenderDevicesCard(ShopDevicesResult.Of(ShopDevicesStatus.Unsupported));
            card.IsVisible.Should().BeFalse("сервер без company/devices/ — плитки нет");
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ п. 3: «?» над разделом

    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Kyrgyz)]
    [InlineData(1024, 640, UiTheme.Dark, AppLanguage.Kyrgyz)]
    public async Task SectionHelp_Button_Overview_Video_And_Section_Guide(int w, int h, UiTheme theme, AppLanguage lang)
    {
        var shell = await OpenShellAsync(w, h, theme, lang);
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            var button = shell.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SectionHelpButton");
            // 2026-12-26 (аудит владельца): справка и видеоурок «Сводки» есть и на 1024 — «?» в ряду инструментов (WrapPanel), не у кнопок окна.
            button.IsEffectivelyVisible.Should().BeTrue("«?» в «Сводке» есть на любой ширине " + tag);
            var tools = Field<WrapPanel>(shell, "OverviewTools");
            ReferenceEquals(button.Parent, tools).Should().Be(w < 1280, "на узком окне «?» — в ряду инструментов " + tag);
            var helpBox = new Rect(button.TranslatePoint(new Point(0, 0), shell)!.Value, button.Bounds.Size);
            helpBox.Right.Should().BeLessThanOrEqualTo(w + 1, tag);
            foreach (var other in tools.Children.Where(c => c.IsVisible && !ReferenceEquals(c, button)))
            {
                var box = new Rect(other.TranslatePoint(new Point(0, 0), shell)!.Value, other.Bounds.Size);
                box.Intersects(helpBox).Should().BeFalse($"«?» не налезает на {other.Name ?? other.GetType().Name} {tag}");
            }
            var title = Field<TextBlock>(shell, "DashboardTitle");
            new Rect(title.TranslatePoint(new Point(0, 0), shell)!.Value, title.Bounds.Size).Intersects(helpBox).Should().BeFalse("«?» не налезает на заголовок " + tag);
            shell.HelpKey.Should().Be("overview");
            var content = shell.BuildHelpContent();
            ((Panel)content).Children.OfType<TextBlock>().Select(t => t.Text ?? "").Should().Contain(t => t.Length > 40, "подсказка в несколько слов");
            var link = ((Panel)content).Children.OfType<Button>().Single(b => b.Name == "SectionHelpLink");
            ((string)link.Content!).Should().Contain(Tr.T("Видеоурок", "Видеосабак", "Video lesson", "Video ders", "Video dars"), "у статьи «Сводки» есть анимация");

            // Подсказка открывается и помещается в окне (2026-12-26: и на узком тоже).
            {
                var flyout = (Flyout)button.Flyout!;
                flyout.ShowAt(button);
                UiShot.Settle(6, 30);
                var popupPanel = (Control)flyout.Content!;
                popupPanel.Bounds.Width.Should().BeGreaterThan(100, tag).And.BeLessThanOrEqualTo(400, tag);
                Save(shell, "help-overview-" + tag);
                flyout.Hide();
            }

            // Раздел со статьёй без анимации — «Инструкция с картинками»; переход по ссылке — «База знаний».
            Open(shell, "devices", () => new ShopDevicesWindow());
            shell.HelpKey.Should().Be("devices");
            button.IsEffectivelyVisible.Should().BeTrue("в разделе «?» есть всегда " + tag);
            var sectionFlyout = (Flyout)button.Flyout!;
            sectionFlyout.ShowAt(button);
            UiShot.Settle(6, 30);
            ((Control)sectionFlyout.Content!).Bounds.Width.Should().BeGreaterThan(100, tag).And.BeLessThanOrEqualTo(400, tag);
            Save(shell, "help-devices-" + tag);
            sectionFlyout.Hide();
            ((Panel)shell.BuildHelpContent()).Children.OfType<Button>().Should().NotContain(b => b.Name == "SectionHelpLink", "у «Касс магазина» статьи нет — без ссылки");
            Open(shell, "timesheet", () => new StaffTimesheetWindow());
            shell.HelpKey.Should().Be("timesheet");
            var guide = ((Panel)shell.BuildHelpContent()).Children.OfType<Button>().Single(b => b.Name == "SectionHelpLink");
            ((string)guide.Content!).Should().Be(Tr.T("Инструкция с картинками", "Сүрөттөр менен нускама", "Illustrated guide", "Resimli kılavuz", "Rasmli qo'llanma"));
            guide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(8, 30);
            shell.OwnedWindows.OfType<KnowledgeBaseWindow>().Should().ContainSingle("ссылка открывает базу знаний на статье раздела");
            shell.HelpKey.Should().BeNull("у самой «Базы знаний» «?» не нужен");
            shell.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SectionHelpButton").IsVisible.Should().BeFalse();
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task SectionHelp_AllEntries_FiveLanguages_And_ArticlesExist()
    {
        await TestHost.WarmAsync();
        var keys = OwnerSectionHelp.Keys.ToList();
        keys.Should().HaveCountGreaterThan(40, "подсказка у каждого раздела владельца");
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, lang);
            var texts = keys.Select(k => OwnerSectionHelp.For(k)!.Text()).ToList();
            texts.Should().OnlyContain(t => t.Length > 30 && t.Length < 260, $"2–3 предложения ({lang})");
        }
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var key in keys)
            if (OwnerSectionHelp.For(key)!.ArticleId is { } id)
                KnowledgeBaseWindow.ArticleHasAnimation(id).Should().NotBeNull($"статья «{id}» раздела «{key}» есть в kb.json");
    }
}
