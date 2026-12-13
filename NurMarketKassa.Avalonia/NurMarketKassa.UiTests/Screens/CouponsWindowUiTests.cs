using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>Общая подготовка окна «Скидочные купоны» для проверок раскладки (<see cref="TextNotClippedTests.ExtraWindows"/> и FormFieldsOverlapUiTests берут окна отсюда).</summary>
internal static class CouponsUiFixture
{
    /// <summary>Окно «Выдать» с выбранным именным клиентом (все поля и подсказки на экране).</summary>
    public static Window CreateIssueWindow()
    {
        var window = new CouponsWindow();
        var t = typeof(CouponsWindow);
        const BindingFlags I = BindingFlags.NonPublic | BindingFlags.Instance;
        t.GetField("_client", I)!.SetValue(window, new ClientOption { Id = "c-ui", DisplayName = "Айгуль Темирова · +996700111222", Name = "Айгуль Темирова", Phone = "+996700111222" });
        t.GetField("_clientLevel", I)!.SetValue(window, VisitLevel.Regular);
        t.GetField("_clientReceipts", I)!.SetValue(window, (int?)7);
        t.GetMethod("SetPersonal", I)!.Invoke(window, [true]);
        return window;
    }

    /// <summary>Вкладка «Выданные» с тремя купонами: действует, заблокирован, почти израсходован.</summary>
    public static Window CreateIssuedWindow()
    {
        var prefs = UserPreferences.Instance;
        var old = prefs.CouponsJson;
        var now = DateTimeOffset.UtcNow;
        var list = new List<CouponRecord>();
        list = CouponRegistry.Issue(list, new CouponRegistry.IssueSpec(true, 10, 7, 30, 500, "c-ui", "Айгуль Темирова", "+996700111222", "regular"), now).Records;
        var blocked = CouponRegistry.Issue(list, new CouponRegistry.IssueSpec(false, 150, 12, null, null, null, null, null, null), now);
        list = blocked.Records;
        CouponRegistry.Block(list, blocked.Record.Id, now);
        list = CouponRegistry.Issue(list, new CouponRegistry.IssueSpec(true, 5, 24, 90, null, null, null, null, null), now).Records;
        prefs.CouponsJson = CouponRegistry.Serialize(list);
        var window = new CouponsWindow();
        window.Closed += (_, _) => prefs.CouponsJson = old;
        window.ShowTabForTests(issued: true);
        return window;
    }
}

/// <summary>2026-12-10: окно «Скидочные купоны» — кнопки и подсказки на 5 языках, предпросмотр ленты следует за формой, выдача пишет только хэш в реестр, печать идёт через подмену принтера
/// (настоящий принтер не нужен), ошибка принтера не отменяет выданный купон, именной купон требует клиента, «Выданные» показывают остаток и блокировку.</summary>
[Collection("UiScenarios")]
public sealed class CouponsWindowUiTests : IDisposable
{
    private const BindingFlags Inst = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    private readonly string? _registry = UserPreferences.Instance.CouponsJson;

    public CouponsWindowUiTests()
    {
        TestHost.Ensure();
        UserPreferences.Instance.CouponsJson = null;
        CouponsWindow.CanWriteOverride = true;
    }

    public void Dispose()
    {
        UserPreferences.Instance.CouponsJson = _registry;
        CouponsWindow.CanWriteOverride = null;
        CouponsWindow.PickClientOverride = null;
        CouponsWindow.PickLogoOverride = null;
        CouponPrint.PrintOverride = null;
    }

    private static T Field<T>(Window w, string name) => (T)typeof(CouponsWindow).GetField(name, Inst)!.GetValue(w)!;

    private static Task Call(Window w, string method, params object[] args) => (Task)typeof(CouponsWindow).GetMethod(method, Inst)!.Invoke(w, args)!;

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public void Window_ShowsAllControls_HonestCounterNote_AndPreview(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var window = new CouponsWindow();
        try
        {
            window.Show();
            UiShot.Settle(5);
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
            window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "CouponCounterNote").IsEffectivelyVisible.Should().BeTrue($"сказано, что счётчик пока свой у каждой кассы ({lang})");
            foreach (var name in new[] { "CouponBearer", "CouponPersonal", "CouponKindPercent", "CouponKindSum", "CouponUses7", "CouponUses12", "CouponUses24", "CouponUses31", "CouponUsesCustom",
                         "CouponValidity", "CouponMinReceipt", "CouponTitle", "CouponText", "CouponTerms", "CouponIssuePrint", "CouponIssueOnly", "CouponCopies" })
                window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name).IsEffectivelyVisible.Should().BeTrue($"{name} виден ({lang})");
            Field<TextBlock>(window, "_previewTop").Text.Should().NotBeNullOrWhiteSpace("предпросмотр ленты построен");
            Field<TextBlock>(window, "_previewBottom").Text.Should().NotBeNullOrWhiteSpace();
            texts.Should().NotContain(t => t.Contains("Tr.T") || t.Contains("{0}"));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Preview_FollowsTheForm_DiscountUsesAndClient()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new CouponsWindow();
        try
        {
            window.Show();
            UiShot.Settle(3);
            Field<TextBox>(window, "_valueBox").Text = "15";
            UiShot.Settle(2);
            Field<TextBlock>(window, "_previewTop").Text.Should().Contain("15 %").And.Contain("На предъявителя");
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CouponUses24").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(2);
            Field<TextBlock>(window, "_previewTop").Text.Should().Contain("24 из 24");

            CouponsWindow.PickClientOverride = _ => Task.FromResult<ClientOption?>(new ClientOption { Id = "c-1", DisplayName = "Айгуль Т. · +996700111222", Name = "Айгуль Т.", Phone = "+996700111222" });
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CouponPersonal").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Call(window, "PickClientAsync");
            UiShot.Settle(3);
            Field<TextBlock>(window, "_previewTop").Text.Should().Contain("Для: Айгуль Т.").And.NotContain("На предъявителя");
            Field<TextBlock>(window, "_clientText").Text.Should().Contain("Айгуль Т.");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Issue_StoresOnlyTheHash_PrintsCopies_AndShowsTheCouponInIssued()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var printed = new List<string>();
        CouponPrint.PrintOverride = text => { printed.Add(text); return null; };
        var window = new CouponsWindow();
        try
        {
            window.Show();
            UiShot.Settle(3);
            Field<TextBox>(window, "_valueBox").Text = "10";
            Field<ComboBox>(window, "_copies").SelectedIndex = 1; // 2 копии
            await Call(window, "IssueAsync", true);
            UiShot.Settle(3);

            var records = CouponRegistry.Parse(UserPreferences.Instance.CouponsJson);
            records.Should().ContainSingle();
            var json = UserPreferences.Instance.CouponsJson!;
            printed.Should().HaveCount(2, "две копии");
            var qrLine = printed[0].Split('\n').Single(l => l.StartsWith("QR\t"));
            var code = qrLine[3..];
            CouponCode.TryParse(code, out _).Should().BeTrue();
            json.Should().NotContain(code, "в реестре компании кода нет — только хэш");
            CouponRegistry.Verify(code, records, DateTimeOffset.UtcNow, _ => 0, null).Status.Should().Be(CouponStatus.Ok);
            CouponCodeVault.Default.TryGet(records[0].Id).Should().Be(code, "код хранится только в зашифрованном файле этого ПК");
            Field<TextBlock>(window, "_notice").IsVisible.Should().BeTrue();
            Field<TextBlock>(window, "_error").IsVisible.Should().BeFalse();
            printed[0].Should().Contain("СКИДКА 10 %").And.Contain("Применений: 7 из 7").And.Contain("Один купон — один чек");

            window.ShowTabForTests(issued: true);
            UiShot.Settle(3);
            window.GetVisualDescendants().OfType<TextBlock>().Any(t => (t.Text ?? "").Contains("…" + records[0].Last2)).Should().BeTrue("строка в «Выданных»");
            var reprint = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CouponReprint_" + records[0].Id);
            reprint.IsEnabled.Should().BeTrue("код есть на этом ПК");
            printed.Clear();
            await Call(window, "ReprintAsync", records[0]);
            printed.Should().ContainSingle().Which.Should().Contain("QR\t" + code);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task PrinterError_DoesNotCancelTheIssuedCoupon_AndSaysHowToPrintLater()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        CouponPrint.PrintOverride = _ => "Принтер не отвечает.";
        var window = new CouponsWindow();
        try
        {
            window.Show();
            UiShot.Settle(3);
            await Call(window, "IssueAsync", true);
            UiShot.Settle(2);
            CouponRegistry.Parse(UserPreferences.Instance.CouponsJson).Should().ContainSingle("купон выдан, хотя печать не удалась");
            var error = Field<TextBlock>(window, "_error");
            error.IsVisible.Should().BeTrue();
            error.Text.Should().Contain("Принтер не отвечает").And.Contain("Выданные");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task PersonalCoupon_NeedsAClient_AndBadValuesAreRefusedWithoutIssuing()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new CouponsWindow();
        try
        {
            window.Show();
            UiShot.Settle(3);
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CouponPersonal").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Call(window, "IssueAsync", false);
            Field<TextBlock>(window, "_error").Text.Should().Contain("выберите клиента");

            window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CouponBearer").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            foreach (var bad in new[] { "", "abc", "0", "101", "-5" })
            {
                Field<TextBox>(window, "_valueBox").Text = bad;
                await Call(window, "IssueAsync", false);
                Field<TextBlock>(window, "_error").IsVisible.Should().BeTrue($"«{bad}» не принимается");
            }
            CouponRegistry.Parse(UserPreferences.Instance.CouponsJson).Should().BeEmpty("ничего не выдано");

            CouponsWindow.CanWriteOverride = false;
            Field<TextBox>(window, "_valueBox").Text = "10";
            await Call(window, "IssueAsync", false);
            Field<TextBlock>(window, "_error").Text.Should().Contain("владелец и администратор");
            CouponRegistry.Parse(UserPreferences.Instance.CouponsJson).Should().BeEmpty("без права записи реестр не трогаем");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Uzbek)]
    public void IssuedTab_ShowsLeftUses_BlockedMark_AndDisablesReprintWithoutCode(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var window = CouponsUiFixture.CreateIssuedWindow();
        try
        {
            window.Show();
            UiShot.Settle(4);
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
            texts.Count(t => t.Contains('7') && t.Contains("500")).Should().BeGreaterThan(0, "остаток и минимальная сумма первого купона");
            window.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("CouponReprint_") == true).Should().HaveCount(3)
                .And.OnlyContain(b => !b.IsEnabled, "коды этих купонов на этом ПК не сохранены (записи созданы напрямую)");
            window.GetVisualDescendants().OfType<Button>().Count(b => b.Name?.StartsWith("CouponBlock_") == true).Should().Be(3);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 8): «Выдать и напечатать» и «Только выдать» — закреплённым подвалом: видны без прокрутки на 1024×640 и 1366×768 (раньше — в самом низу прокрутки формы).</summary>
    [AvaloniaTheory]
    [InlineData(1024, 640, AppLanguage.Russian)]
    [InlineData(1024, 640, AppLanguage.Kyrgyz)]
    [InlineData(1024, 640, AppLanguage.Uzbek)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    [InlineData(1366, 768, AppLanguage.Kyrgyz)]
    public void IssueButtons_ArePinnedFooter_VisibleWithoutScrolling(int width, int height, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var window = CouponsUiFixture.CreateIssueWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiShot.Settle(5);
            var windowHeight = window.Bounds.Height;
            windowHeight.Should().BeLessThanOrEqualTo(height + 0.5);
            foreach (var name in new[] { "CouponIssuePrint", "CouponIssueOnly" })
            {
                var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                button.IsEffectivelyVisible.Should().BeTrue($"{name} виден ({width}x{height} {lang})");
                button.GetVisualAncestors().OfType<ScrollViewer>().Should().BeEmpty($"{name} не внутри прокрутки формы — закреплён подвалом");
                var top = button.TranslatePoint(new Avalonia.Point(0, 0), window)!.Value.Y;
                var bottom = button.TranslatePoint(new Avalonia.Point(0, button.Bounds.Height), window)!.Value.Y;
                top.Should().BeGreaterThanOrEqualTo(0);
                bottom.Should().BeLessThanOrEqualTo(windowHeight + 0.5, $"{name} целиком в окне ({width}x{height} {lang})");
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
