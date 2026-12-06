using System.Net.Http;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05: подтверждение удаления из чека сканом бейджа старшего в настоящих окнах (Avalonia.Headless): скан не остаётся в поле, бейдж администратора
/// закрывает окно кода, бейдж кассира / без связи — нет, штрихкод товара остаётся «неверным кодом», PIN бейджа спрашивается, без разрешения бейдж отбрасывается;
/// окна на 5 языках помещаются на 1366×768; настройка по умолчанию выключена; в «Удалено из чека» видно, кто подтвердил бейджем.</summary>
[Collection("UiScenarios")]
public sealed class RemovalBadgeApprovalUiTests : IDisposable
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "rmbadge-ui-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly bool _savedEnabled = UserPreferences.Instance.RemovalBadgeApproval;
    private readonly string? _savedApproval = UserPreferences.Instance.RemovalApprovalBadgesJson;
    private readonly string? _savedLogin = UserPreferences.Instance.CashierBadgesJson;
    private readonly List<string> _validated = new();
    private string? _serverJson;
    private bool _offline;

    public RemovalBadgeApprovalUiTests()
    {
        TestHost.Ensure();
        CashierBadgeInputGuard.EnsureRegistered();
        Directory.CreateDirectory(_dir);
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
    }

    public void Dispose()
    {
        var p = UserPreferences.Instance;
        p.RemovalBadgeApproval = _savedEnabled;
        p.RemovalApprovalBadgesJson = _savedApproval;
        p.CashierBadgesJson = _savedLogin;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private string Issue(string employee, string? pin = null)
    {
        var (list, code, _) = CashierBadgeRegistry.Issue(Array.Empty<CashierBadgeRecord>(), employee, "Тест", null, DateTimeOffset.UtcNow, null, pin);
        _serverJson = CashierBadgeRegistry.Serialize(list);
        return code;
    }

    private RemovalBadgeApproval Service() => new(
        new CashierBadgeThrottle(Path.Combine(_dir, "attempts.json")),
        () => (null, null),
        _ => _offline ? throw new HttpRequestException("нет связи") : Task.FromResult<(string?, string?)>((null, _serverJson)),
        _ => Task.FromResult<IReadOnlyList<RemovalBadgeStaff>>(new[] { new RemovalBadgeStaff("adm-1", "Админ Тест", "admin"), new RemovalBadgeStaff("cash-1", "Кассир Тест", "cashier") }));

    private PasswordPromptDialog Open(bool allowBadge = true, string title = "Удаление товара", string message = "Введите свой код доступа, чтобы удалить «Хлеб» из чека.")
    {
        var dialog = new PasswordPromptDialog(title, message, entered => { _validated.Add(entered); return entered == "654321"; });
        if (allowBadge)
            typeof(PasswordPromptDialog).GetMethod("AllowSeniorBadge", Any)!.Invoke(dialog, [Service()]);
        dialog.Show();
        UiShot.Settle(4, 20);
        dialog.Activate();
        UiShot.Settle(2, 20);
        return dialog;
    }

    private static string? Approver(PasswordPromptDialog d) => (string?)typeof(PasswordPromptDialog).GetProperty("BadgeApprover")!.GetValue(d);

    private static TextBox Box(Window w) => w.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "PasswordBox");

    private static TextBlock Block(Window w, string name) => w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == name);

    private static void Wait(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++)
            UiShot.Settle(1, 20);
    }

    [AvaloniaFact]
    public void AdminBadge_ClosesTheCodeWindow_AndNeverReachesTheField()
    {
        var code = Issue("adm-1");
        var dialog = Open();
        var typed = new List<string>();
        var box = Box(dialog);
        box.TextChanged += (_, _) => typed.Add(box.Text ?? "");
        CashierBadgeLoginUiTests.ScanByKeys(dialog, box, code);
        Wait(() => !dialog.IsVisible);
        dialog.IsVisible.Should().BeFalse("бейдж администратора подтверждает удаление");
        Approver(dialog).Should().Be("Админ Тест");
        _validated.Should().BeEmpty("строка бейджа не уходит в проверку кода");
        (box.Text ?? "").Should().BeEmpty();
        var tail = code[^12..];
        typed.Where(t => t.Contains(tail, StringComparison.OrdinalIgnoreCase)).Should().BeEmpty("секрет в поле не появлялся");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void CashierBadge_OrNoConnection_KeepsTheWindow_AndCodeStillWorks(bool offline)
    {
        var code = Issue(offline ? "adm-1" : "cash-1");
        _offline = offline;
        var dialog = Open();
        try
        {
            CashierBadgeLoginUiTests.ScanByKeys(dialog, Box(dialog), code);
            Wait(() => Block(dialog, "ErrorText").IsVisible);
            dialog.IsVisible.Should().BeTrue();
            Approver(dialog).Should().BeNull();
            Block(dialog, "ErrorText").Text.Should().Be(RemovalBadgeApproval.Message(new RemovalBadgeResult(offline ? RemovalBadgeStatus.Unverifiable : RemovalBadgeStatus.NotSenior)));
            (Box(dialog).Text ?? "").Should().BeEmpty();

            UiDrive.Type(dialog, Box(dialog), "654321");
            UiDrive.Click(dialog, UiDrive.Find<Button>(dialog, "ConfirmButton"));
            Wait(() => !dialog.IsVisible);
            dialog.IsVisible.Should().BeFalse("прежний способ — кодом — работает");
            Approver(dialog).Should().BeNull();
        }
        finally { dialog.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public void ProductBarcode_IsJustAWrongCode()
    {
        Issue("adm-1");
        var dialog = Open();
        try
        {
            CashierBadgeLoginUiTests.ScanByKeys(dialog, Box(dialog), "4700001234567");
            dialog.IsVisible.Should().BeTrue();
            Approver(dialog).Should().BeNull();
            _validated.Should().Equal("4700001234567");
            Block(dialog, "ErrorText").IsVisible.Should().BeTrue();
        }
        finally { dialog.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public void WithoutPermission_TheBadgeIsDropped_AsBefore()
    {
        var code = Issue("adm-1");
        var dialog = Open(allowBadge: false);
        try
        {
            CashierBadgeLoginUiTests.ScanByKeys(dialog, Box(dialog), code);
            UiShot.Settle(5, 20);
            dialog.IsVisible.Should().BeTrue();
            Block(dialog, "BadgeText").IsVisible.Should().BeFalse("при выключенной настройке окно прежнее");
            (Box(dialog).Text ?? "").Should().BeEmpty();
            _validated.Should().BeEmpty();
        }
        finally { dialog.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public void BadgeWithPin_AsksThePin_ThenApproves()
    {
        var code = Issue("adm-1", pin: "2580");
        var dialog = Open();
        try
        {
            CashierBadgeLoginUiTests.ScanByKeys(dialog, Box(dialog), code);
            Wait(() => dialog.OwnedWindows.Count > 0);
            var pin = dialog.OwnedWindows.Single();
            pin.GetType().Name.Should().Be("CashierBadgePinWindow");
            UiShot.Settle(6, 100); // человек набирает PIN дольше, чем перехват гасит «второй Enter» сканера (400 мс)
            dialog.IsVisible.Should().BeTrue("без PIN удаление не подтверждено");
            Approver(dialog).Should().BeNull();
            var field = pin.GetVisualDescendants().OfType<TextBox>().First();
            UiDrive.Type(pin, field, "2580");
            pin.KeyPress(Key.Return, RawInputModifiers.None, PhysicalKey.Enter, null);
            Wait(() => !dialog.IsVisible);
            dialog.IsVisible.Should().BeFalse();
            Approver(dialog).Should().Be("Админ Тест");
        }
        finally
        {
            foreach (var w in dialog.OwnedWindows.ToList())
                w.Close();
            dialog.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, UiTheme.Light)]
    [InlineData(AppLanguage.Kyrgyz, UiTheme.Touch)]
    [InlineData(AppLanguage.English, UiTheme.Light)]
    [InlineData(AppLanguage.Turkish, UiTheme.Touch)]
    [InlineData(AppLanguage.Uzbek, UiTheme.Dark)]
    public void CodeWindow_WithBadgeHintAndLongestRefusal_FitsTheScreen(AppLanguage lang, UiTheme theme)
    {
        UiShot.Setup(theme, lang);
        var code = Issue("adm-1");
        _offline = true;
        var dialog = Open();
        try
        {
            CashierBadgeLoginUiTests.ScanByKeys(dialog, Box(dialog), code);
            Wait(() => Block(dialog, "ErrorText").IsVisible);
            UiShot.Settle(4, 20);
            dialog.Bounds.Height.Should().BeLessThanOrEqualTo(768);
            var parts = new Control[] { Block(dialog, "MessageText"), Box(dialog), Block(dialog, "BadgeText"), Block(dialog, "ErrorText"), UiDrive.Find<Button>(dialog, "ConfirmButton") };
            var rects = parts.Select(c => new Rect(c.TranslatePoint(default, dialog)!.Value, c.Bounds.Size)).ToList();
            for (var i = 0; i < parts.Length; i++)
            {
                rects[i].Bottom.Should().BeLessThanOrEqualTo(dialog.Bounds.Height + 0.5, $"{parts[i].Name} внутри окна ({lang})");
                rects[i].Right.Should().BeLessThanOrEqualTo(dialog.Bounds.Width + 0.5, $"{parts[i].Name} внутри окна ({lang})");
                if (i > 0)
                    rects[i].Top.Should().BeGreaterThanOrEqualTo(rects[i - 1].Bottom - 0.5, $"{parts[i].Name} не налезает на предыдущее ({lang})");
            }
            foreach (var text in new[] { Block(dialog, "BadgeText"), Block(dialog, "ErrorText") })
                text.DesiredSize.Height.Should().BeLessThanOrEqualTo(text.Bounds.Height + 1, $"{text.Name} не обрезан ({lang})");
            Save(dialog, $"removal-badge-code-{lang}-{theme}");
        }
        finally { dialog.Close(); UiShot.Pump(); }
    }

    private static void Save(Window w, string name)
    {
        using var shot = UiShot.Render(w);
        using var image = SkiaSharp.SKImage.FromBitmap(shot);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task SettingsCard_IsOffByDefault_AndFits(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.RemovalBadgeApproval = false;
        UserPreferences.Instance.RemovalApprovalBadgesJson = null;
        var view = new OperationsSettingsView();
        view.LoadBankQrSettings();
        var window = new Window { Content = view };
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            var check = view.FindControl<CheckBox>("RemovalBadgeCheck")!;
            check.IsChecked.Should().BeFalse("по умолчанию выключено");
            view.FindControl<Button>("MyRemovalBadgeButton")!.IsVisible.Should().BeFalse();
            view.FindControl<Button>("RevokeRemovalBadgesButton")!.IsVisible.Should().BeFalse();
            check.BringIntoView();
            UiShot.Settle(3, 20);
            var desc = view.FindControl<TextBlock>("RemovalBadgeDesc")!;
            foreach (var c in new Control[] { check, desc })
            {
                var right = c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X;
                right.Should().BeLessThanOrEqualTo(1366.5, $"{c.Name} помещается по ширине ({lang})");
            }
            desc.DesiredSize.Height.Should().BeLessThanOrEqualTo(desc.Bounds.Height + 1);
            check.DesiredSize.Width.Should().BeLessThanOrEqualTo(((Control)check.Parent!).Bounds.Width + 1, $"подпись тумблера не обрезана ({lang})");
            Save(window, $"removal-badge-settings-{lang}");
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public void ApprovalQrWindow_UsesItsOwnRegistry_AndFits(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var (list, _, _) = CashierBadgeRegistry.Issue(Array.Empty<CashierBadgeRecord>(), "adm-1", "Админ Тест", null, DateTimeOffset.UtcNow);
        UserPreferences.Instance.CashierBadgesJson = null;
        UserPreferences.Instance.RemovalApprovalBadgesJson = CashierBadgeRegistry.Serialize(list);
        var type = typeof(LoginWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Settings.CashierBadgeWindow")!;
        var window = (Window)Activator.CreateInstance(type, "adm-1", "Админ Тест", null, true)!;
        try
        {
            window.Show();
            UiShot.Settle(5);
            ((Button)type.GetField("_revoke", Any)!.GetValue(window)!).IsVisible.Should().BeTrue("действующий QR найден в реестре подтверждений");
            type.GetField("_code", Any)!.SetValue(window, "NMBADGE:v1:a1b2c3d4e5f6:00112233445566778899aabbccddeeff");
            type.GetField("_issuedUntil", Any)!.SetValue(window, (DateTimeOffset?)null);
            ((Control)type.GetField("_qrFrame", Any)!.GetValue(window)!).IsVisible = true;
            type.GetMethod("RefreshOutputs", Any)!.Invoke(window, null);
            UiShot.Settle(5);
            window.Bounds.Height.Should().BeLessThanOrEqualTo(768, $"окно помещается ({lang})");
            var card = (CashierBadgeCard)type.GetMethod("Card", Any)!.Invoke(window, null)!;
            card.Should().BeOfType<RemovalApprovalBadgeCard>("на бумаге — подсказка про удаления, а не про экран входа");
            window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Classes.Any(c => c.StartsWith("modal-")))
                .Should().OnlyContain(b => b.TranslatePoint(new Point(0, b.Bounds.Height), window)!.Value.Y <= window.Bounds.Height + 0.5);
            Save(window, $"removal-badge-window-{lang}");
        }
        finally { window.Close(); UiShot.Pump(); }
    }

    [AvaloniaFact]
    public async Task RemovalLog_ShowsWhoApprovedByBadge()
    {
        var company = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
        var savedCompany = company.GetValue(null);
        var savedPath = CartRemovalLogStore.FilePath;
        CartRemovalLogStore.FilePath = Path.Combine(_dir, "removals.jsonl");
        company.SetValue(null, new CompanyDto { Id = "co-rmbadge-ui" });
        Window? window = null;
        try
        {
            CartRemovalLogStore.Append(new[]
            {
                new CartRemovalRecord { At = DateTimeOffset.Now, CompanyId = "co-rmbadge-ui", Cashier = "Кассир Тест", Title = "Хлеб", Quantity = 1, LineTotal = 50,
                    ConfirmedBy = CartRemovalLogStore.BadgeConfirmation("Админ Тест") },
            });
            await CartRemovalLogStore.FlushAsync();
            window = new CartRemovalsWindow();
            window.Show();
            Wait(() => UiDrive.AllText(window).Contains("Админ Тест", StringComparison.Ordinal));
            UiDrive.AllText(window).Should().Contain("Бейдж: Админ Тест");
            var row = window.GetVisualDescendants().OfType<Border>().First(b => ToolTip.GetTip(b) is string);
            ((string)ToolTip.GetTip(row)!).Should().Contain("Бейдж старшего: Админ Тест").And.NotContain("@badge");
            Save(window, "removal-badge-journal");
        }
        finally
        {
            window?.Close();
            UiShot.Pump();
            CartRemovalLogStore.FilePath = savedPath;
            company.SetValue(null, savedCompany);
        }
    }
}
