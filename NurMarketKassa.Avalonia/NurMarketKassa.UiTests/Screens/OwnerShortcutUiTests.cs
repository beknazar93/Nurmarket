using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (этап 3 «касса и программа владельца вместе»): настоящие ярлыки Windows и значки Linux в ПОДМЕНЁННЫХ папках, окна кассы о программе
/// владельца и их раскладка на 1024×768 и 1366×768. Рабочий стол, «Пуск», папка установки и данные владельца этого ПК не читаются и не меняются.</summary>
[Collection("UiScenarios")]
public sealed class OwnerShortcutUiTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly CompanyDto? _company = CompanyInfoService.LastCompany;
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly bool _isOwner = AppMode.IsOwner;
    private readonly bool _sections = AppMode.OwnerSectionsInKassa;
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private readonly string _base = Path.Combine(Path.GetTempPath(), "owner-shortcut-" + Guid.NewGuid().ToString("N"));
    private readonly string _exe;
    private int _launched;

    private string Root => Path.Combine(_base, "install");
    private string Desktop => Path.Combine(_base, "desktop");
    private string Menu => Path.Combine(_base, "menu");
    private string Shortcut => Path.Combine(Desktop, "NurCRM Владелец.lnk");
    private string LinuxEntry => Path.Combine(Menu, "nurmarket-owner.desktop");

    public OwnerShortcutUiTests()
    {
        TestHost.Ensure();
        foreach (var dir in new[] { Root, Desktop, Menu, Path.Combine(_base, "owner-data") })
            Directory.CreateDirectory(dir);
        _exe = Path.Combine(Root, "NurMarketKassa.Avalonia.exe");
        File.WriteAllText(_exe, "");
        OwnerShortcuts.RootDirOverride = Root;
        OwnerShortcuts.FoldersOverride = [Desktop, Menu];
        OwnerShortcuts.ExeOverride = _exe;
        OwnerShortcuts.LinuxOverride = false;
        OwnerShortcuts.LaunchOverride = () => _launched++;
        OwnerDataProbe.OwnerRootOverride = Path.Combine(_base, "owner-data");
        OwnerDataProbe.SharedRootOverride = Path.Combine(_base, "shared");
        OwnerDataProbe.OwnerRunningOverride = () => false;
        IsOwnerProp.SetValue(null, false);
        AppMode.OwnerSectionsInKassa = false;
        var payload = JsonDocument.Parse("{\"role\":\"owner\",\"email\":\"u@test.kg\"}").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    public void Dispose()
    {
        OwnerShortcuts.RootDirOverride = null;
        OwnerShortcuts.FoldersOverride = null;
        OwnerShortcuts.ExeOverride = null;
        OwnerShortcuts.LinuxOverride = null;
        OwnerShortcuts.LaunchOverride = null;
        OwnerDataProbe.OwnerRootOverride = null;
        OwnerDataProbe.SharedRootOverride = null;
        OwnerDataProbe.OwnerRunningOverride = null;
        EmployeeAccessGate.CurrentUserProvider = _user;
        IsOwnerProp.SetValue(null, _isOwner);
        AppMode.OwnerSectionsInKassa = _sections;
        UserPreferences.Instance.LastKnownPlanName = _plan;
        LastCompany.SetValue(null, _company);
        try { Directory.Delete(_base, true); } catch (IOException) { }
    }

    private static void Plan(string name) =>
        LastCompany.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = name, Features = new List<string>() });

    private static Window Kassa()
    {
        var kassa = new Window { Width = 1024, Height = 700 };
        kassa.Show();
        UiShot.Settle(2);
        return kassa;
    }

    private static async Task<T> DialogAsync<T>(Window kassa) where T : Window
    {
        var until = Environment.TickCount64 + 20000;
        while (Environment.TickCount64 < until)
        {
            UiShot.Settle(1);
            if (kassa.OwnedWindows.OfType<T>().FirstOrDefault(w => w.IsVisible) is { } dialog)
                return dialog;
            await Task.Delay(30);
        }
        throw new InvalidOperationException("окно не открылось: " + typeof(T).Name);
    }

    private static async Task FinishAsync(Task task)
    {
        var until = Environment.TickCount64 + 20000;
        while (!task.IsCompleted && Environment.TickCount64 < until)
        {
            UiShot.Settle(1);
            await Task.Delay(30);
        }
        task.IsCompleted.Should().BeTrue();
        await task;
    }

    private static void Press(Window dialog, string name)
    {
        UiDrive.Find<Button>(dialog, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(4);
    }

    [AvaloniaFact]
    public void Real_shortcut_is_created_and_removed_in_replaced_folders_only()
    {
        var host = OwnerShortcuts.Host;
        host.Supported.Should().BeTrue();
        host.History.Should().Be(OwnerShortcutHistory.None);
        host.Create().Should().BeTrue();
        File.Exists(Shortcut).Should().BeTrue();
        host.OwnShortcutInstalled.Should().BeTrue();
        host.History.Should().Be(OwnerShortcutHistory.Created);
        host.Remove();
        File.Exists(Shortcut).Should().BeFalse();
        host.History.Should().Be(OwnerShortcutHistory.Refused);
        // карточка в настройках: человек возвращает ярлык сам на любом тарифе — и убрать его потом не предлагаем
        OwnerShortcuts.ApplyChoice(withOwner: true);
        File.Exists(Shortcut).Should().BeTrue();
        host.ReadNote(OwnerShortcutFlow.RemovalOfferedNote).Should().NotBeNull();
    }

    [AvaloniaFact]
    public void Update_hook_does_not_create_shortcut_while_new_install_is_undecided()
    {
        OwnerShortcuts.MarkInstallChoicePending();
        OwnerShortcuts.Host.ChoicePending.Should().BeTrue();
        OwnerShortcuts.EnsureCreated(evenIfCreatedBefore: false);
        File.Exists(Shortcut).Should().BeFalse();
        OwnerShortcuts.Host.MarkSkippedByTariff();
        OwnerShortcuts.Host.ClearChoicePending();
        OwnerShortcuts.EnsureCreated(evenIfCreatedBefore: false); // следующее обновление: на «Старте» ярлык так и не появляется
        File.Exists(Shortcut).Should().BeFalse();
        OwnerShortcuts.Host.History.Should().Be(OwnerShortcutHistory.SkippedByTariff);
    }

    [AvaloniaFact]
    public void Without_replaced_folders_a_test_run_never_manages_shortcuts()
    {
        OwnerShortcuts.FoldersOverride = null;
        OwnerShortcuts.Host.Supported.Should().BeFalse();
        OwnerShortcuts.IsInstalled().Should().BeFalse();
    }

    [AvaloniaFact]
    public void Linux_entry_is_managed_and_removed_by_hand_is_respected()
    {
        OwnerShortcuts.LinuxOverride = true;
        var host = OwnerShortcuts.Host;
        host.CreatesMissingSilently.Should().BeFalse();
        host.History.Should().Be(OwnerShortcutHistory.None);
        File.WriteAllText(Path.Combine(Menu, "nurmarket-kassa.desktop"), "x"); // прежний скрипт ставил оба значка; остался один — второй убрали
        host.History.Should().Be(OwnerShortcutHistory.Created);
        OwnerShortcuts.ApplyChoice(withOwner: true);
        File.ReadAllText(LinuxEntry).Should().Contain($"Exec=\"{_exe}\" --owner");
        host.OwnShortcutInstalled.Should().BeTrue();
        OwnerShortcuts.ApplyChoice(withOwner: false);
        File.Exists(LinuxEntry).Should().BeFalse();
        File.WriteAllText(LinuxEntry, "Exec=\"/other/NurMarketKassa.Avalonia\" --owner");
        OwnerShortcuts.RemoveShortcutsOnly();
        File.Exists(LinuxEntry).Should().BeTrue("чужой значок не трогаем");
    }

    [AvaloniaFact]
    public async Task New_install_start_then_upgrade_creates_shortcut_and_offers_to_open()
    {
        OwnerShortcuts.MarkInstallChoicePending();
        var kassa = Kassa();
        try
        {
            var prompt = new OwnerShortcutPrompt();
            LastCompany.SetValue(null, null);
            UserPreferences.Instance.LastKnownPlanName = "Старт"; // без связи: только сохранённое название
            await FinishAsync(prompt.TickAsync(kassa, () => false));
            OwnerShortcuts.Host.ChoicePending.Should().BeTrue();

            Plan("Старт");
            await FinishAsync(prompt.TickAsync(kassa, () => false));
            OwnerShortcuts.Host.ChoicePending.Should().BeFalse();
            File.Exists(Shortcut).Should().BeFalse();
            kassa.OwnedWindows.Should().BeEmpty();

            Plan("Стандарт");
            await FinishAsync(prompt.TickAsync(kassa, () => true)); // чек с товарами: ярлык есть, окно подождёт
            File.Exists(Shortcut).Should().BeTrue();
            kassa.OwnedWindows.Should().BeEmpty();
            var run = prompt.TickAsync(kassa, () => false);
            Press(await DialogAsync<OwnerShortcutDialog>(kassa), "OwnerShortcutPrimary");
            await FinishAsync(run);
            _launched.Should().Be(1);

            Plan("Старт"); // обратно: ничего не удаляется
            run = prompt.TickAsync(kassa, () => false);
            Press(await DialogAsync<OwnerShortcutDialog>(kassa), "OwnerShortcutSecondary"); // «Оставить»
            await FinishAsync(run);
            File.Exists(Shortcut).Should().BeTrue();
            await FinishAsync(new OwnerShortcutPrompt().TickAsync(kassa, () => false));
            kassa.OwnedWindows.Should().BeEmpty("предлагаем один раз");
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData("OwnerShortcutSecondary", false)]
    [InlineData("OwnerShortcutPrimary", true)]
    public async Task New_install_on_standard_asks_as_before(string button, bool withOwner)
    {
        OwnerShortcuts.MarkInstallChoicePending();
        Plan("Стандарт");
        var kassa = Kassa();
        try
        {
            var run = new OwnerShortcutPrompt().TickAsync(kassa, () => false);
            Press(await DialogAsync<OwnerShortcutDialog>(kassa), button);
            await FinishAsync(run);
            File.Exists(Shortcut).Should().Be(withOwner);
            OwnerShortcuts.Host.ChoicePending.Should().BeFalse();
            OwnerShortcuts.Host.History.Should().Be(withOwner ? OwnerShortcutHistory.Created : OwnerShortcutHistory.Refused);
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Existing_client_removes_shortcut_only_by_button_and_owner_data_stays()
    {
        OwnerShortcuts.Host.Create();
        var data = Path.Combine(_base, "owner-data", "user-settings.json");
        File.WriteAllText(data, "{}");
        Plan("Мини");
        var kassa = Kassa();
        try
        {
            var run = new OwnerShortcutPrompt().TickAsync(kassa, () => false);
            var dialog = await DialogAsync<OwnerShortcutDialog>(kassa);
            File.Exists(Shortcut).Should().BeTrue("до нажатия ничего не убрано");
            Press(dialog, "OwnerShortcutPrimary");
            await FinishAsync(run);
            File.Exists(Shortcut).Should().BeFalse();
            File.ReadAllText(data).Should().Be("{}");
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData("offline_operations.json", "{\"Operations\":[{\"Status\":\"pending\"}]}")]
    [InlineData("offline_operations.json", "не json")]
    public async Task Removal_is_not_offered_with_unsent_or_unreadable_owner_data(string file, string text)
    {
        OwnerShortcuts.Host.Create();
        File.WriteAllText(Path.Combine(_base, "owner-data", file), text);
        Plan("Старт");
        var kassa = Kassa();
        try
        {
            await FinishAsync(new OwnerShortcutPrompt().TickAsync(kassa, () => false));
            kassa.OwnedWindows.Should().BeEmpty();
            File.Exists(Shortcut).Should().BeTrue();
            OwnerShortcuts.Host.ReadNote(OwnerShortcutFlow.RemovalOfferedNote).Should().BeNull("предложим, когда отправит");
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Upgrade_with_unfinished_receiving_warns_first()
    {
        var previous = (ReceivingDraftStore.DataDirOverride, ReceivingDraftStore.Disabled);
        ReceivingDraftStore.DataDirOverride = Path.Combine(_base, "kassa-draft");
        ReceivingDraftStore.Disabled = false;
        var kassa = Kassa();
        try
        {
            OwnerShortcuts.Host.MarkSkippedByTariff();
            Directory.CreateDirectory(ReceivingDraftStore.DataDirOverride);
            File.WriteAllText(ReceivingDraftStore.PathFor(ReceivingDraftSlots.Warehouse),
                ReceivingDraftStore.Serialize(new ReceivingDraftFile { Lines = { new ReceivingDraftLine { ProductName = "x", Quantity = 1 } } }));
            Plan("Стандарт");
            var run = new OwnerShortcutPrompt().TickAsync(kassa, () => false);
            var warning = await DialogAsync<PosAlertDialog>(kassa);
            kassa.OwnedWindows.OfType<OwnerShortcutDialog>().Should().BeEmpty("сначала предупреждение");
            UiDrive.AllText(warning).Should().Contain("Черновик останется в кассе");
            warning.Close();
            var dialog = await DialogAsync<OwnerShortcutDialog>(kassa);
            dialog.Close();
            await FinishAsync(run);
            _launched.Should().Be(0);
            File.Exists(ReceivingDraftStore.PathFor(ReceivingDraftSlots.Warehouse)).Should().BeTrue();
        }
        finally
        {
            (ReceivingDraftStore.DataDirOverride, ReceivingDraftStore.Disabled) = previous;
            kassa.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Matrix() =>
        from m in NewWindowCheck.Matrix()
        from kind in new[] { "choice", "removal", "upgrade" }
        select m.Append(kind).ToArray();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Dialogs_fit_without_overlaps(int w, int h, UiTheme theme, AppLanguage language, string kind)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, language);
        await NewWindowCheck.Check(
            () => kind == "choice" ? OwnerShortcutPrompt.ChoiceDialog() : kind == "removal" ? OwnerShortcutPrompt.RemovalDialog() : OwnerShortcutPrompt.UpgradeDialog(true),
            "owner-shortcut-" + kind, theme, language, new UiSize(w, h));
    }
}
