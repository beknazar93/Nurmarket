using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-13 (аудит 13.12, пакет «Старт», С-1…С-4, С-9): снимок «что было включено до схемы «Старт»» (StartSchemeGrandfather).
/// Платное, настроенное во время пробы, после неё закрывается; то, что клиент имел до обновления, не отнимается (скрытые разделы, 1С, экран, слепой пересчёт, принтер этикеток);
/// вторые весы без загруженного тарифа не добавляются; владельца в лимите сотрудников считают по id. Модули и addons — во временной папке, сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class StartSchemeGrandfatherTests : IDisposable
{
    private const string CompanyId = "c-start-grandfather";
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly DateTime? _previousGrace = UserPreferences.Instance.ScalesGraceUntil;
    private readonly string? _previousLabelPrinter = UserPreferences.Instance.LabelPrinterDevicePath;
    private readonly List<string> _previousHidden = UserPreferences.Instance.HiddenSections.ToList();
    private readonly bool _previousBlind = UserPreferences.Instance.BlindCashCount;
    private readonly bool _previousRevisionBlind = UserPreferences.Instance.RevisionBlind;
    private readonly bool _previousAskRemoval = UserPreferences.Instance.AskCartRemovalReason;
    private readonly bool _previousBadge = UserPreferences.Instance.RemovalBadgeApproval;
    private readonly bool _previousDisplayEnabled = UserPreferences.Instance.CustomerDisplay.IsEnabled;
    private readonly string? _previousScreen = UserPreferences.Instance.CustomerDisplay.SelectedScreenId;
    private readonly int? _previousWindowX = UserPreferences.Instance.CustomerDisplay.WindowX;
    private readonly TariffCatalog? _previousCatalog = TariffApi.CachedCatalog;
    private readonly Func<JsonElement>? _previousUser = EmployeeAccessGate.CurrentUserProvider;
    private readonly string? _previousMarker = UserPreferences.Instance.StartSchemeSnapshotAt;
    private readonly bool _previousScalesUnlocked = UserPreferences.Instance.ScalesUnlocked;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-grandfather-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _legacyDir = Path.Combine(Path.GetTempPath(), "nm-grandfather-old-" + Guid.NewGuid().ToString("N")[..8]);

    public StartSchemeGrandfatherTests()
    {
        var prefs = UserPreferences.Instance;
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        FuncModules.DirOverride = _dir;
        OperationsGate.FolderOverride = _dir;
        CustomerDisplayGate.FolderOverride = _dir;
        StartSchemeGrandfather.FolderOverride = _dir;
        StartSchemeGrandfather.LegacyFolderOverride = _legacyDir; // 2026-12-13 (Н-1): «старая папка» снимка (корень установки)
        StartSchemeGrandfather.SaveSettings = () => { }; // отметку «снимок взят» в настоящий файл настроек прогона не пишем
        StartSchemeGrandfather.ScalesCountProbe = null;
        StartSchemeGrandfather.TodayOverride = () => new DateTime(2026, 12, 13); // 2026-12-13: «сегодня» для 30-дневной льготы
        StartSchemeGrandfather.ResetForTests();
        prefs.StartSchemeSnapshotAt = null;
        prefs.ScalesUnlocked = false;
        prefs.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        prefs.HiddenSections.Clear();
        prefs.LabelPrinterDevicePath = null;
        prefs.BlindCashCount = false;
        prefs.RevisionBlind = false;
        prefs.AskCartRemovalReason = false;
        prefs.RemovalBadgeApproval = false;
        prefs.CustomerDisplay.IsEnabled = false;
        prefs.CustomerDisplay.SelectedScreenId = null;
        prefs.CustomerDisplay.WindowX = null;
        prefs.ScalesGraceUntil = new DateTime(2020, 1, 1);
        TariffApi.SetCatalogForTests(null);
        ServerAddons.ResetMemory();
        WriteAddons(loaded: true);
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 7);
        FuncModuleAccess.TodayOverride = () => new DateTime(2026, 12, 13);
        PaidTools.StartSchemeEnabled = true;
        User("owner", "7");
        SetPlan("start", "Старт");
        Modules(false);
    }

    public void Dispose()
    {
        var prefs = UserPreferences.Instance;
        PaidTools.StartSchemeEnabled = true;
        StartSchemeGrandfather.ResetForTests();
        StartSchemeGrandfather.FolderOverride = null;
        StartSchemeGrandfather.LegacyFolderOverride = null;
        StartSchemeGrandfather.KassaFolderOverride = null;
        StartSchemeGrandfather.OwnerOverride = null;
        StartSchemeGrandfather.TodayOverride = null;
        StartSchemeGrandfather.SaveSettings = () => UserPreferences.Instance.SaveToDisk();
        StartSchemeGrandfather.ScalesCountProbe = null;
        prefs.StartSchemeSnapshotAt = _previousMarker;
        prefs.ScalesUnlocked = _previousScalesUnlocked;
        CustomerDisplayGate.FolderOverride = null;
        OperationsGate.FolderOverride = null;
        FuncModuleAccess.AppVersionOverride = null;
        FuncModuleAccess.TodayOverride = null;
        FuncModules.Reset();
        FuncModules.DirOverride = null;
        CompanyModules.SetForTests(null);
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        ServerCapabilities.SetPlanForTests(null);
        TariffApi.SetCatalogForTests(_previousCatalog);
        EmployeeAccessGate.CurrentUserProvider = _previousUser;
        LastCompany.SetValue(null, _previousCompany);
        prefs.LastDataAccountKey = _previousAccount;
        prefs.LastKnownPlanName = _previousPlan;
        prefs.ScalesGraceUntil = _previousGrace;
        prefs.LabelPrinterDevicePath = _previousLabelPrinter;
        prefs.BlindCashCount = _previousBlind;
        prefs.RevisionBlind = _previousRevisionBlind;
        prefs.AskCartRemovalReason = _previousAskRemoval;
        prefs.RemovalBadgeApproval = _previousBadge;
        prefs.CustomerDisplay.IsEnabled = _previousDisplayEnabled;
        prefs.CustomerDisplay.SelectedScreenId = _previousScreen;
        prefs.CustomerDisplay.WindowX = _previousWindowX;
        prefs.HiddenSections.Clear();
        prefs.HiddenSections.AddRange(_previousHidden);
        try { Directory.Delete(_dir, true); } catch { }
        try { Directory.Delete(_legacyDir, true); } catch { }
    }

    private void WriteAddons(bool loaded)
    {
        var file = Path.Combine(_dir, "server-addons.json");
        if (!loaded)
        {
            if (File.Exists(file))
                File.Delete(file);
            ServerAddons.ResetMemory();
            return;
        }
        File.WriteAllText(file, "{\"v\":1,\"account\":\"" + AppPaths.CompanyKey(CompanyId) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[]}");
        ServerAddons.ReloadFromDiskForStand();
    }

    private static void User(string role, string id)
    {
        var payload = JsonDocument.Parse("{\"role\":\"" + role + "\",\"id\":" + id + ",\"email\":\"u@test.kg\"}").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    private static void SetPlan(string code, string name)
    {
        UserPreferences.Instance.LastKnownPlanName = name;
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = name, Features = new List<string>() });
        ServerCapabilities.SetPlanForTests(new PlanInfo(code, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
            new PlanLimits(null, null, null), null, null));
    }

    /// <summary>Модули, которые сервер предлагает; <paramref name="connected"/> — подключены ли они (проба идёт / куплено).</summary>
    private static void Modules(bool connected)
    {
        var ids = new[] { FuncModuleIds.KassaPlus, PaidTools.StaffAccessModule, PaidTools.MenuSectionsModule, PaidTools.DataTransferModule, PaidTools.Export1CModule, PaidTools.OperationsModule, FuncModuleIds.LabelsScales };
        var json = "{\"plan\":\"start\",\"items\":[" + string.Join(",", ids.Select(id =>
            "{\"id\":\"" + id + "\",\"enabled\":" + (connected ? "true" : "false") + ",\"source\":\"" + (connected ? "trial" : "off") + "\",\"free_on_plan\":false,\"monthly\":\"200.00\"}")) + "]}";
        using var doc = JsonDocument.Parse(json);
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
    }

    /// <summary>Клиент включил платное: экран покупателя, слепой пересчёт, ревизия вслепую, причина удаления, бейдж, принтер этикеток, скрытый раздел.</summary>
    private static void ConfigureEverything()
    {
        var prefs = UserPreferences.Instance;
        prefs.CustomerDisplay.IsEnabled = true;
        prefs.CustomerDisplay.SelectedScreenId = "\\\\.\\DISPLAY2";
        prefs.BlindCashCount = true;
        prefs.RevisionBlind = true;
        prefs.AskCartRemovalReason = true;
        prefs.RemovalBadgeApproval = true;
        prefs.LabelPrinterDevicePath = "USB001";
        prefs.HiddenSections.Add("kassa.restock");
    }

    // ------------------------------------------------------------------ С-1: проба не делает платное бесплатным навсегда

    [Fact]
    public void Trial_ConfiguredAfterSnapshot_ClosesWhenTrialEnds_ValuesNotErased_ReopenOnPurchase()
    {
        StartSchemeGrandfather.Capture(freshInstall: false); // до обновления ничего платного не было включено
        Modules(true);
        ConfigureEverything(); // проба идёт — клиент всё настроил

        Modules(false); // проба закончилась
        CustomerDisplayGate.ConfiguredBefore.Should().BeFalse("экран настроен во время пробы — не «был до схемы»");
        CustomerDisplayGate.Available.Should().BeFalse();
        CustomerDisplayGate.Active.Should().BeFalse();
        OperationsGate.BlindCashCount.Should().BeFalse();
        OperationsGate.RevisionBlind.Should().BeFalse();
        OperationsGate.AskCartRemovalReason.Should().BeFalse();
        OperationsGate.RemovalBadgeApproval.Should().BeFalse();
        OperationsGate.KeptWithoutPurchase.Should().BeFalse();
        OperationsGate.HasSilencedSettings.Should().BeTrue("владельцу покажем плашку: настройки сохранены, но не действуют");
        StartSchemeGrandfather.LabelPrinter.Should().BeFalse();
        SectionVisibility.IsHidden("kassa.restock").Should().BeFalse("скрытое во время пробы снова показывается");

        var prefs = UserPreferences.Instance;
        prefs.BlindCashCount.Should().BeTrue("сохранённые значения не стираются");
        prefs.HiddenSections.Should().Contain("kassa.restock");
        prefs.CustomerDisplay.SelectedScreenId.Should().NotBeNullOrEmpty();

        Modules(true); // купил
        CustomerDisplayGate.Active.Should().BeTrue();
        OperationsGate.BlindCashCount.Should().BeTrue();
        SectionVisibility.IsHidden("kassa.restock").Should().BeTrue();
    }

    [Fact]
    public void FreshInstall_NothingIsGrandfathered_AndOneCEntryClosed()
    {
        ConfigureEverything(); // новая установка: даже если что-то настроено — «до схемы» не было
        StartSchemeGrandfather.Capture(freshInstall: true);
        CustomerDisplayGate.ConfiguredBefore.Should().BeFalse();
        OperationsGate.BlindCashCount.Should().BeFalse();
        StartSchemeGrandfather.LabelPrinter.Should().BeFalse();
        SectionVisibility.IsHidden("kassa.restock").Should().BeFalse();
        PaidTools.IsOpen(PaidTool.Export1C).Should().BeFalse("новой установке «Выгрузка в 1С» только по покупке");
        PaidTools.IsOpen(PaidTool.DataTransfer).Should().BeFalse();
    }

    [Fact]
    public void Upgrade_EverythingConfiguredBeforeSchemeKeepsWorking_WithoutPurchase()
    {
        ConfigureEverything(); // настроено ДО обновления
        StartSchemeGrandfather.Capture(freshInstall: false);

        CustomerDisplayGate.ConfiguredBefore.Should().BeTrue();
        CustomerDisplayGate.Active.Should().BeTrue("экран, настроенный до схемы, работает без покупки");
        OperationsGate.BlindCashCount.Should().BeTrue();
        OperationsGate.RevisionBlind.Should().BeTrue();
        OperationsGate.AskCartRemovalReason.Should().BeTrue();
        OperationsGate.RemovalBadgeApproval.Should().BeTrue();
        OperationsGate.KeptWithoutPurchase.Should().BeTrue();
        StartSchemeGrandfather.LabelPrinter.Should().BeTrue();
        SectionVisibility.IsHidden("kassa.restock").Should().BeTrue("С-2: пункт, скрытый владельцем, обновление не возвращает кассиру");
        SectionVisibility.IsHidden("kassa.salary").Should().BeFalse("нескрытое — как было");
    }

    [Fact]
    public void Upgrade_MenuSectionHiddenAfterSnapshot_IsNotKeptWithoutPurchase()
    {
        StartSchemeGrandfather.Capture(freshInstall: false);
        UserPreferences.Instance.HiddenSections.Add("kassa.restock");
        SectionVisibility.IsHidden("kassa.restock").Should().BeFalse("скрыто уже после снимка и без покупки «Разделов меню»");
    }

    // ------------------------------------------------------------------ С-3: «Выгрузка в 1С» и «Перенос данных»

    [Fact]
    public void Upgrade_OneCExportAndDataTransfer_StayOpen_OtherSettingsToolsStayLocked()
    {
        StartSchemeGrandfather.Capture(freshInstall: false);
        PaidTools.IsOpen(PaidTool.Export1C).Should().BeTrue("у кассы до обновления выгрузка в 1С была");
        PaidTools.IsOpen(PaidTool.DataTransfer).Should().BeTrue();
        PaidTools.IsOpen(PaidTool.Employees).Should().BeTrue("2026-12-13: «Сотрудники и доступы» — на 30 дней льготы действующему клиенту");
        PaidTools.IsOpen(PaidTool.MenuSections).Should().BeFalse("остальное — по схеме «Старт»");
        PaidTools.IsOpen(PaidTool.Operations).Should().BeFalse();
    }

    // ------------------------------------------------------------------ снимок один раз и на диске

    [Fact]
    public void Snapshot_IsWrittenOnce_AndReadBackAfterRestart()
    {
        ConfigureEverything();
        StartSchemeGrandfather.Capture(freshInstall: false);
        File.Exists(Path.Combine(_dir, "start-scheme-before.json")).Should().BeTrue();

        // «перезапуск»: в памяти пусто, настройки уже другие (клиент выключил) — снимок берётся с диска, а не пересчитывается
        StartSchemeGrandfather.ResetForTests();
        UserPreferences.Instance.BlindCashCount = false;
        UserPreferences.Instance.HiddenSections.Clear();
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue();
        StartSchemeGrandfather.HiddenKept("kassa.restock").Should().BeTrue();

        // повторный вызов в том же запуске ничего не меняет
        UserPreferences.Instance.RevisionBlind = false;
        StartSchemeGrandfather.Capture(freshInstall: true);
        StartSchemeGrandfather.Legacy.Should().BeTrue();
    }

    [Fact]
    public void NoSnapshot_OldRuleByLiveValue_NothingTakenFromClient()
    {
        // снимок не взят (тест, старт до чтения настроек) — прежнее правило «по живому значению»
        ConfigureEverything();
        StartSchemeGrandfather.Captured.Should().BeFalse();
        CustomerDisplayGate.ConfiguredBefore.Should().BeTrue();
        OperationsGate.BlindCashCount.Should().BeTrue();
        PaidTools.IsOpen(PaidTool.Export1C).Should().BeFalse();
    }

    [Fact]
    public void Standard_Unaffected_ByTheSnapshot()
    {
        SetPlan("standard", "Стандарт");
        StartSchemeGrandfather.Capture(freshInstall: true);
        UserPreferences.Instance.BlindCashCount = true;
        OperationsGate.BlindCashCount.Should().BeTrue("на «Стандарте» раздел «Операции» открыт");
        PaidTools.IsOpen(PaidTool.Export1C).Should().BeTrue();
    }

    // ------------------------------------------------------------------ С-4: вторые весы без загруженного тарифа

    [Fact]
    public void Scales_Start_PlanNotLoaded_SecondScaleCannotBeAdded_ButOneIsFree()
    {
        WriteAddons(loaded: false); // первый запуск без интернета: список дополнений не получен
        TariffGate.ScalesOneFreePlan.Should().BeTrue();
        TariffGate.CanAddScale(0).Should().BeTrue("одни весы бесплатны");
        TariffGate.CanAddScale(1).Should().BeFalse("второе без подтверждённого модуля — закрыто");
        TariffGate.ScalesMultiOpen.Should().BeTrue("показ и работа уже настроенных весов не закрываются");
    }

    [Fact]
    public void Scales_Start_PlanLoaded_StillClosedWithoutModule_AndOpenOnStandard()
    {
        TariffGate.CanAddScale(1).Should().BeFalse();
        SetPlan("standard", "Стандарт");
        TariffGate.CanAddScale(5).Should().BeTrue();
    }

    // ------------------------------------------------------------------ Н-1: снимок переживает удаление программы

    [Fact]
    public void Snapshot_IsStoredInRoamingFolder_NotNextToTheInstall_AndMarkerIsWrittenToSettings()
    {
        ConfigureEverything();
        StartSchemeGrandfather.Capture(freshInstall: false);
        File.Exists(Path.Combine(_dir, "start-scheme-before.json")).Should().BeTrue("новая папка — рядом с настройками (Roaming)");
        Directory.Exists(_legacyDir).Should().BeFalse("в корень установки (Local) снимок больше не пишется");
        UserPreferences.Instance.StartSchemeSnapshotAt.Should().NotBeNullOrEmpty("отметка «снимок взят» — в user-settings.json");
    }

    [Fact]
    public void Snapshot_OldFileInLocalFolder_IsReadOnceAndMovedToRoaming()
    {
        Directory.CreateDirectory(_legacyDir);
        File.WriteAllText(Path.Combine(_legacyDir, "start-scheme-before.json"),
            "{\"V\":1,\"TakenAt\":\"2026-12-12 10:00\",\"FreshInstall\":false,\"CustomerDisplay\":false,\"BlindCashCount\":true,\"RevisionBlind\":false,\"AskCartRemovalReason\":false,\"RemovalBadgeApproval\":false,\"LabelPrinter\":false,\"HiddenSections\":[\"kassa.restock\"]}");
        ConfigureEverything(); // после снимка клиент включил ещё и остальное — оно не должно попасть в «было до схемы»
        StartSchemeGrandfather.Capture(freshInstall: false);

        StartSchemeGrandfather.BlindCashCount.Should().BeTrue();
        StartSchemeGrandfather.CustomerDisplay.Should().BeFalse("снимок прочитан из старого файла, а не взят заново с текущих настроек");
        StartSchemeGrandfather.RevisionBlind.Should().BeFalse();
        File.Exists(Path.Combine(_dir, "start-scheme-before.json")).Should().BeTrue("перенесён в Roaming");
        File.Exists(Path.Combine(_legacyDir, "start-scheme-before.json")).Should().BeFalse("старый файл убран");
        UserPreferences.Instance.StartSchemeSnapshotAt.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Snapshot_FileLost_ButMarkerInSettings_IsNotRetakenFromCurrentSettings()
    {
        // 1.18.7 уже работала: снимок взят, потом клиент во время пробы всё включил, а файл снимка пропал (стёрт вручную / сбой диска)
        StartSchemeGrandfather.Capture(freshInstall: false);
        UserPreferences.Instance.StartSchemeSnapshotAt.Should().NotBeNullOrEmpty();
        ConfigureEverything();
        File.Delete(Path.Combine(_dir, "start-scheme-before.json"));
        StartSchemeGrandfather.ResetForTests();

        StartSchemeGrandfather.Capture(freshInstall: false); // настройки есть (не новая установка), отметка стоит
        CustomerDisplayGate.ConfiguredBefore.Should().BeFalse("настроено во время пробы — «до схемы» не считается, даже если файла нет");
        OperationsGate.BlindCashCount.Should().BeFalse();
        StartSchemeGrandfather.LabelPrinter.Should().BeFalse();
        SectionVisibility.IsHidden("kassa.restock").Should().BeFalse();
        PaidTools.IsOpen(PaidTool.Export1C).Should().BeFalse();
        UserPreferences.Instance.BlindCashCount.Should().BeTrue("сохранённые значения не стёрты");
    }

    [Fact]
    public void Snapshot_NoFile_NoMarker_UpgradeFromOldVersion_KeepsConfiguredThings()
    {
        // правило «обновление со старой версии сохраняет настроенное» не сломано: файла и отметки нет (1.18.6 → 1.18.7), настройки есть
        UserPreferences.Instance.StartSchemeSnapshotAt.Should().BeNull();
        ConfigureEverything();
        StartSchemeGrandfather.Capture(freshInstall: false);
        CustomerDisplayGate.Active.Should().BeTrue();
        OperationsGate.BlindCashCount.Should().BeTrue();
        PaidTools.IsOpen(PaidTool.Export1C).Should().BeTrue();
    }

    [Fact]
    public void Snapshot_ReadFromFile_WritesMarker_ForSettingsThatHadNone()
    {
        StartSchemeGrandfather.Capture(freshInstall: false);
        UserPreferences.Instance.StartSchemeSnapshotAt = null; // файл настроек от более старой сборки
        StartSchemeGrandfather.ResetForTests();
        StartSchemeGrandfather.Capture(freshInstall: false);
        UserPreferences.Instance.StartSchemeSnapshotAt.Should().NotBeNullOrEmpty();
    }

    // ------------------------------------------------------------------ Н-2: скрытые до схемы разделы можно вернуть без покупки

    [Fact]
    public void MenuSections_HiddenBeforeScheme_CardIsAvailable_OnlyShowIsAllowed()
    {
        ConfigureEverything(); // скрыт kassa.restock до схемы
        StartSchemeGrandfather.Capture(freshInstall: false);

        SectionVisibility.HasKeptHidden.Should().BeTrue();
        SectionVisibility.CardAvailable.Should().BeTrue("раньше карточка скрывалась, а скрытие продолжало действовать — тупик");
        SectionVisibility.CanChange("kassa.restock").Should().BeTrue("вернуть пункт в меню можно");
        SectionVisibility.CanChange("kassa.salary").Should().BeFalse("скрывать новый раздел без покупки нельзя");

        UserPreferences.Instance.HiddenSections.Remove("kassa.restock"); // «показать»
        SectionVisibility.IsHidden("kassa.restock").Should().BeFalse();
        SectionVisibility.CanChange("kassa.restock").Should().BeFalse("снова скрыть без покупки нельзя");
        SectionVisibility.HasKeptHidden.Should().BeFalse();
    }

    [Fact]
    public void MenuSections_NothingHiddenBeforeScheme_CardClosedWithoutPurchase_OpenAfterPurchase()
    {
        StartSchemeGrandfather.Capture(freshInstall: false);
        SectionVisibility.CardAvailable.Should().BeFalse();
        SectionVisibility.CanChange("kassa.salary").Should().BeFalse();
        Modules(true);
        SectionVisibility.CardAvailable.Should().BeTrue();
        SectionVisibility.CanChange("kassa.salary").Should().BeTrue("модуль подключён — переключатели работают как раньше");
    }

    // ------------------------------------------------------------------ Н-3: весы, заведённые во время пробы

    [Fact]
    public void Scales_SnapshotRecordsCount_OnlyFirstNGetProducts_WithoutModule()
    {
        StartSchemeGrandfather.ScalesCountProbe = () => 3; // до обновления было 3 весов
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.ScalesCount.Should().BeNull("число записывается при старте приложения, когда список весов готов");
        TariffGate.ScalesSendLimit.Should().Be(int.MaxValue, "числа нет — не ограничиваем");

        StartSchemeGrandfather.RecordScalesCount();
        StartSchemeGrandfather.ScalesCount.Should().Be(3);
        StartSchemeGrandfather.ScalesCountProbe = () => 5; // потом добавили ещё (проба)
        StartSchemeGrandfather.RecordScalesCount();
        StartSchemeGrandfather.ScalesCount.Should().Be(3, "число пишется один раз");

        TariffGate.ScalesOneFreePlan.Should().BeTrue();
        TariffGate.ScalesSendLimit.Should().Be(3);
        TariffGate.CanSendToScale(0).Should().BeTrue();
        TariffGate.CanSendToScale(2).Should().BeTrue("работавшие до обновления весы не отнимаем");
        TariffGate.CanSendToScale(3).Should().BeFalse("заведённые позже без модуля товары не получают");

        // число переживает перезапуск (читается из файла)
        StartSchemeGrandfather.ResetForTests();
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.ScalesCount.Should().Be(3);
    }

    [Fact]
    public void Scales_FreshInstall_OneScaleOnly_AndNoLimitOnStandardOrWithModuleOrKey()
    {
        StartSchemeGrandfather.ScalesCountProbe = () => 0;
        StartSchemeGrandfather.Capture(freshInstall: true);
        StartSchemeGrandfather.RecordScalesCount();
        TariffGate.ScalesSendLimit.Should().Be(1, "минимум одни весы бесплатны");
        TariffGate.CanSendToScale(0).Should().BeTrue();
        TariffGate.CanSendToScale(1).Should().BeFalse();

        UserPreferences.Instance.ScalesUnlocked = true; // куплен ключ «Весов»
        TariffGate.ScalesSendLimit.Should().Be(int.MaxValue);
        UserPreferences.Instance.ScalesUnlocked = false;
        SetPlan("standard", "Стандарт");
        TariffGate.ScalesSendLimit.Should().Be(int.MaxValue);
    }

    [Fact]
    public void Scales_NoSnapshot_NoLimit_OldRule()
    {
        StartSchemeGrandfather.Captured.Should().BeFalse();
        TariffGate.ScalesSendLimit.Should().Be(int.MaxValue);
    }

    // ------------------------------------------------------------------ 2026-12-13 (п. 1–3): снимок у каждой программы свой; нечитаемый снимок и настройки

    private string KassaDir => Path.Combine(_dir, "kassa");
    private string OwnerDir => Path.Combine(_dir, "owner");
    private static string SnapshotIn(string folder) => Path.Combine(folder, "start-scheme-before.json");

    /// <summary>«Запуск программы»: память забыта, папка снимка — своя (у владельца кассовая — для поиска снимка тестовой сборки).</summary>
    private void StartProgram(string folder, bool owner)
    {
        StartSchemeGrandfather.ResetForTests();
        StartSchemeGrandfather.FolderOverride = folder;
        StartSchemeGrandfather.KassaFolderOverride = KassaDir;
        StartSchemeGrandfather.OwnerOverride = owner;
    }

    [Fact]
    public void TwoPrograms_KassaFirst_OwnerMakesItsOwnSnapshot_KassaFileUntouched()
    {
        var prefs = UserPreferences.Instance;
        StartProgram(KassaDir, owner: false);
        prefs.BlindCashCount = true;
        prefs.HiddenSections.Add("kassa.restock");
        StartSchemeGrandfather.Capture(freshInstall: false);
        var kassaText = File.ReadAllText(SnapshotIn(KassaDir));

        // владелец запускается вторым: свои настройки (слепой пересчёт выключен, ревизия вслепую включена); отметка «снимок брался» могла прийти из настроек кассы
        StartProgram(OwnerDir, owner: true);
        prefs.BlindCashCount = false;
        prefs.RevisionBlind = true;
        prefs.HiddenSections.Clear();
        StartSchemeGrandfather.Capture(freshInstall: false);
        File.Exists(SnapshotIn(OwnerDir)).Should().BeTrue("у программы владельца свой снимок");
        StartSchemeGrandfather.BlindCashCount.Should().BeFalse("снимок владельца — с его настроек, а не кассы");
        StartSchemeGrandfather.RevisionBlind.Should().BeTrue();
        StartSchemeGrandfather.HiddenKept("kassa.restock").Should().BeFalse();
        StartSchemeGrandfather.Legacy.Should().BeTrue("не строгий снимок «файл потерян»: у кассы снимок есть, у владельца он просто ещё не брался");
        File.ReadAllText(SnapshotIn(KassaDir)).Should().Be(kassaText, "чужой снимок не меняется");

        // касса запускается снова — её снимок на месте и не зависит от владельца
        StartProgram(KassaDir, owner: false);
        prefs.BlindCashCount = false;
        prefs.RevisionBlind = false;
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue();
        StartSchemeGrandfather.RevisionBlind.Should().BeFalse();
        StartSchemeGrandfather.HiddenKept("kassa.restock").Should().BeTrue();
    }

    [Fact]
    public void TwoPrograms_OwnerFirst_KassaStillMakesItsOwnSnapshot()
    {
        var prefs = UserPreferences.Instance;
        StartProgram(OwnerDir, owner: true);
        prefs.RevisionBlind = true;
        StartSchemeGrandfather.Capture(freshInstall: false);
        File.Exists(SnapshotIn(KassaDir)).Should().BeFalse("владелец не пишет в папку кассы");
        var ownerText = File.ReadAllText(SnapshotIn(OwnerDir));

        StartProgram(KassaDir, owner: false);
        prefs.StartSchemeSnapshotAt = null; // у настроек кассы своей отметки ещё нет
        prefs.RevisionBlind = false;
        prefs.BlindCashCount = true;
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue("касса не теряет свои функции из-за того, что владелец запустился первым");
        StartSchemeGrandfather.RevisionBlind.Should().BeFalse();
        File.ReadAllText(SnapshotIn(OwnerDir)).Should().Be(ownerText);
    }

    [Fact]
    public void TwoPrograms_SharedSnapshotFromTestBuild_KassaKeepsUsingIt_OwnerMakesOwn()
    {
        Directory.CreateDirectory(KassaDir);
        File.WriteAllText(SnapshotIn(KassaDir),
            "{\"V\":1,\"TakenAt\":\"2026-12-12 10:00\",\"FreshInstall\":false,\"CustomerDisplay\":false,\"BlindCashCount\":true,\"RevisionBlind\":false,\"AskCartRemovalReason\":false,\"RemovalBadgeApproval\":false,\"LabelPrinter\":false,\"HiddenSections\":[],\"ScalesCount\":2}");
        var prefs = UserPreferences.Instance;
        prefs.StartSchemeSnapshotAt = "2026-12-12 10:00"; // отметка стоит

        StartProgram(KassaDir, owner: false);
        prefs.RevisionBlind = true; // включено во время пробы
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue();
        StartSchemeGrandfather.RevisionBlind.Should().BeFalse("общий снимок тестовой сборки кассе подходит как есть");
        StartSchemeGrandfather.ScalesCount.Should().Be(2);
        var sharedText = File.ReadAllText(SnapshotIn(KassaDir)); // касса дописала в него только дату начала льготы

        StartProgram(OwnerDir, owner: true);
        prefs.BlindCashCount = false;
        StartSchemeGrandfather.Capture(freshInstall: false);
        File.Exists(SnapshotIn(OwnerDir)).Should().BeTrue("владелец делает свой снимок");
        StartSchemeGrandfather.RevisionBlind.Should().BeTrue("свой снимок владельца — с его настроек");
        File.ReadAllText(SnapshotIn(KassaDir)).Should().Be(sharedText);
    }

    [Fact]
    public void Owner_OldFileInLocalFolder_IsNotMovedToOwner()
    {
        Directory.CreateDirectory(_legacyDir);
        File.WriteAllText(SnapshotIn(_legacyDir), "{\"V\":1,\"FreshInstall\":false,\"BlindCashCount\":true,\"HiddenSections\":[]}");
        UserPreferences.Instance.RevisionBlind = true;
        StartProgram(OwnerDir, owner: true);
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.BlindCashCount.Should().BeFalse("старый файл в Local — снимок кассы, у владельца он не его");
        StartSchemeGrandfather.RevisionBlind.Should().BeTrue();
        File.Exists(SnapshotIn(_legacyDir)).Should().BeTrue("и не удаляется");
    }

    [Fact]
    public void Kassa_OldFileInLocalFolder_IsMovedToKassaFolder()
    {
        // перенос старого файла из Local — для кассы: файл переезжает в её папку и старый убирается
        Directory.CreateDirectory(_legacyDir);
        File.WriteAllText(SnapshotIn(_legacyDir), "{\"V\":1,\"FreshInstall\":false,\"BlindCashCount\":true,\"HiddenSections\":[]}");
        StartProgram(KassaDir, owner: false);
        StartSchemeGrandfather.Capture(freshInstall: false);
        File.Exists(SnapshotIn(KassaDir)).Should().BeTrue();
        File.Exists(SnapshotIn(_legacyDir)).Should().BeFalse();
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue();
    }

    [Fact]
    public void Snapshot_LockedByAnotherProgram_IsNotOverwritten_AndNothingIsClosedThisRun()
    {
        ConfigureEverything();
        StartSchemeGrandfather.Capture(freshInstall: false);
        var path = SnapshotIn(_dir);
        var before = File.ReadAllText(path);
        StartSchemeGrandfather.ResetForTests();
        UserPreferences.Instance.BlindCashCount = false;
        UserPreferences.Instance.HiddenSections.Clear();

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) // занят (антивирус, вторая программа)
            StartSchemeGrandfather.Capture(freshInstall: false);

        StartSchemeGrandfather.Captured.Should().BeFalse("снимка в этом запуске нет, но он не считается пропавшим");
        File.ReadAllText(path).Should().Be(before, "занятый снимок не затирается ни строгим, ни свежим");
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue("ничего не закрываем");
        StartSchemeGrandfather.Legacy.Should().BeTrue("«Выгрузка в 1С» и «Перенос данных» не закрываются");
        PaidTools.IsOpen(PaidTool.Export1C).Should().BeTrue();

        // освободился — следующий запуск читает прежний снимок
        StartSchemeGrandfather.ResetForTests();
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.Captured.Should().BeTrue();
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue();
        StartSchemeGrandfather.HiddenKept("kassa.restock").Should().BeTrue();
    }

    [Fact]
    public void Snapshot_Truncated_IsNotOverwritten_AndNothingIsClosedThisRun()
    {
        ConfigureEverything();
        StartSchemeGrandfather.Capture(freshInstall: false);
        var path = SnapshotIn(_dir);
        File.WriteAllText(path, "{\"V\":1,\"TakenAt\":\"2026-12-1"); // обрезан
        StartSchemeGrandfather.ResetForTests();
        UserPreferences.Instance.BlindCashCount = false;

        StartSchemeGrandfather.Capture(freshInstall: false);

        StartSchemeGrandfather.Captured.Should().BeFalse();
        File.ReadAllText(path).Should().Be("{\"V\":1,\"TakenAt\":\"2026-12-1", "повреждённый файл не затирается заново взятым снимком");
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue();
        StartSchemeGrandfather.HiddenKept("kassa.restock").Should().BeTrue("скрытое не возвращаем кассиру");
        StartSchemeGrandfather.Legacy.Should().BeTrue();
    }

    [Fact]
    public void Settings_NotRead_NoSnapshotTaken_NothingWritten_NothingClosed()
    {
        // user-settings.json есть, но не прочитан: в памяти настройки по умолчанию — снимок с них закрыл бы клиенту всё настроенное навсегда
        StartSchemeGrandfather.Capture(freshInstall: false, settingsUnread: true);
        File.Exists(SnapshotIn(_dir)).Should().BeFalse("снимок не записан");
        StartSchemeGrandfather.Captured.Should().BeFalse();
        UserPreferences.Instance.StartSchemeSnapshotAt.Should().BeNull("отметка «снимок брался» не ставится");
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue("в этом запуске ничего не закрываем");
        StartSchemeGrandfather.Legacy.Should().BeTrue();

        // следующий запуск: настройки прочитаны — снимок берётся с них
        StartSchemeGrandfather.ResetForTests();
        UserPreferences.Instance.BlindCashCount = true;
        StartSchemeGrandfather.Capture(freshInstall: false);
        File.Exists(SnapshotIn(_dir)).Should().BeTrue();
        StartSchemeGrandfather.BlindCashCount.Should().BeTrue();
        StartSchemeGrandfather.RevisionBlind.Should().BeFalse();
    }

    [Fact]
    public void Settings_NotRead_ExistingSnapshotIsUsed_MarkerNotSaved()
    {
        ConfigureEverything();
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.ResetForTests();
        UserPreferences.Instance.StartSchemeSnapshotAt = null;
        var saved = 0;
        StartSchemeGrandfather.SaveSettings = () => saved++;

        StartSchemeGrandfather.Capture(freshInstall: false, settingsUnread: true);
        StartSchemeGrandfather.Captured.Should().BeTrue("файл снимка цел — действует он");
        saved.Should().Be(0, "настройки по умолчанию в памяти не сохраняем поверх настоящего файла");
        UserPreferences.Instance.StartSchemeSnapshotAt.Should().BeNull();
    }

    [Fact]
    public void Snapshot_IsWrittenAtomically_NoTempFilesLeft()
    {
        ConfigureEverything();
        StartSchemeGrandfather.Capture(freshInstall: false);
        Directory.GetFiles(_dir, "start-scheme-before.json.*.tmp").Should().BeEmpty();
        JsonDocument.Parse(File.ReadAllText(SnapshotIn(_dir))).RootElement.GetProperty("BlindCashCount").GetBoolean().Should().BeTrue();
    }

    // ------------------------------------------------------------------ 2026-12-13 (решение владельца 13.12): 30 дней льготы действующим клиентам «Старта»

    private static void Day(int n) => StartSchemeGrandfather.TodayOverride = () => new DateTime(2026, 12, 13).AddDays(n);

    /// <summary>Сервер предлагает модули склада и остальные, все не подключены: платное закрыто, пока не куплено.</summary>
    private static void AllModulesOff()
    {
        var ids = new[] { FuncModuleIds.KassaPlus, PaidTools.StaffAccessModule, PaidTools.MenuSectionsModule, PaidTools.DataTransferModule, PaidTools.Export1CModule, PaidTools.OperationsModule,
            FuncModuleIds.LabelsScales, FuncModuleIds.StockPro, FuncModuleIds.Branches, FuncModuleIds.AnalyticsPro, FuncModuleIds.DebtsPro };
        var json = "{\"plan\":\"start\",\"items\":[" + string.Join(",", ids.Select(id =>
            "{\"id\":\"" + id + "\",\"enabled\":false,\"source\":\"off\",\"free_on_plan\":false,\"monthly\":\"200.00\"}")) + "]}";
        using var doc = JsonDocument.Parse(json);
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
    }

    private static readonly PaidTool[] LockedAfterGrace =
    {
        PaidTool.WhRevision, PaidTool.WhMovements, PaidTool.WhAnalytics, PaidTool.WhExpiry, PaidTool.WhArchive, PaidTool.WhDuplicates, PaidTool.WhBulkImport, PaidTool.Employees, PaidTool.PriceCheck,
    };

    private static void Restart(bool freshInstall = false)
    {
        StartSchemeGrandfather.ResetForTests();
        StartSchemeGrandfather.Capture(freshInstall);
    }

    [Fact]
    public void Grace_ExistingCustomer_ToolsOpenDays0To30_ClosedOnDay31_OtherModulesNeverOpened()
    {
        AllModulesOff();
        Day(0);
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.GraceUntil.Should().Be(new DateTime(2027, 1, 12), "30 дней от даты снимка, последний день включительно");
        foreach (var tool in StartSchemeGrandfather.GraceTools)
            PaidTools.IsOpen(tool).Should().BeTrue($"{tool}: на срок льготы открыт");
        foreach (var tool in new[] { PaidTool.MenuSections, PaidTool.Operations, PaidTool.LabelPrinter, PaidTool.WhBarcodes, PaidTool.WhShopCheck, PaidTool.MenuRestock })
            PaidTools.IsLocked(tool).Should().BeTrue($"{tool}: остальные платные модули льгота не открывает");
        FuncModuleAccess.IsOn(FuncModuleIds.StockPro).Should().BeFalse("в Маркетплейсе модуль не «куплен»");

        Day(29);
        StartSchemeGrandfather.GraceActive.Should().BeTrue();
        PaidTools.IsOpen(PaidTool.WhRevision).Should().BeTrue();
        Day(30);
        StartSchemeGrandfather.GraceDaysLeft.Should().Be(0, "30-й день — последний");
        PaidTools.IsOpen(PaidTool.WhRevision).Should().BeTrue();
        Day(31);
        StartSchemeGrandfather.GraceActive.Should().BeFalse();
        foreach (var tool in LockedAfterGrace)
            PaidTools.IsLocked(tool).Should().BeTrue($"{tool}: после срока — обычная блокировка");
    }

    [Fact]
    public void Grace_FreshInstall_And_Reinstall_GetNoGrace()
    {
        AllModulesOff();
        Day(0);
        StartSchemeGrandfather.Capture(freshInstall: true); // новая установка: настроек не было
        StartSchemeGrandfather.GraceActive.Should().BeFalse();
        PaidTools.IsLocked(PaidTool.WhRevision).Should().BeTrue();
        PaidTools.IsLocked(PaidTool.Employees).Should().BeTrue();

        // повторная установка с настройками: снимок потерян, а отметка «снимок брался» осталась — строгий снимок, льготы нет
        StartSchemeGrandfather.ResetForTests();
        File.Delete(SnapshotIn(_dir));
        Day(40);
        UserPreferences.Instance.StartSchemeSnapshotAt = "2026-12-13 10:00";
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.GraceActive.Should().BeFalse("снимок «файл потерян» — льготу не продлеваем");
        PaidTools.IsLocked(PaidTool.WhRevision).Should().BeTrue();
    }

    [Fact]
    public void Grace_RestartAndReinstallOfTheProgram_DoNotExtendTheTerm()
    {
        AllModulesOff();
        Day(0);
        StartSchemeGrandfather.Capture(freshInstall: false);
        Day(20);
        Restart();
        StartSchemeGrandfather.GraceUntil.Should().Be(new DateTime(2027, 1, 12), "повторный запуск дату начала не меняет");
        Day(35);
        UserPreferences.Instance.StartSchemeSnapshotAt = null; // файл настроек от старой версии
        Restart(); // переустановка программы: Roaming (снимок и настройки) на месте
        StartSchemeGrandfather.GraceActive.Should().BeFalse();
        PaidTools.IsLocked(PaidTool.WhRevision).Should().BeTrue();
    }

    [Fact]
    public void Grace_ClockSetBack_DoesNotExtendTheTerm()
    {
        AllModulesOff();
        Day(0);
        StartSchemeGrandfather.Capture(freshInstall: false);
        Day(20);
        Restart();
        Day(5); // часы вернули назад
        StartSchemeGrandfather.GraceDaysLeft.Should().Be(10, "используется последняя виденная дата (день 20), а не сегодняшняя");
        Restart();
        StartSchemeGrandfather.GraceDaysLeft.Should().Be(10);
        Day(31);
        Restart();
        Day(-100);
        StartSchemeGrandfather.GraceActive.Should().BeFalse("перевод часов назад после окончания срока его не возвращает");
        Restart();
        StartSchemeGrandfather.GraceActive.Should().BeFalse();
        PaidTools.IsLocked(PaidTool.Employees).Should().BeTrue();
    }

    [Fact]
    public void Grace_SnapshotWithoutDate_TermCountsFromFirstLaunchOfThisVersion()
    {
        AllModulesOff();
        File.WriteAllText(SnapshotIn(_dir),
            "{\"V\":1,\"TakenAt\":\"2026-12-01 10:00\",\"FreshInstall\":false,\"CustomerDisplay\":false,\"BlindCashCount\":false,\"RevisionBlind\":false,\"AskCartRemovalReason\":false,\"RemovalBadgeApproval\":false,\"LabelPrinter\":false,\"HiddenSections\":[]}");
        Day(7);
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.GraceUntil.Should().Be(new DateTime(2026, 12, 13).AddDays(37));
        File.ReadAllText(SnapshotIn(_dir)).Should().Contain("\"GraceFrom\":\"2026-12-20\"", "дата записана в сам снимок");
        Day(37);
        Restart();
        StartSchemeGrandfather.GraceActive.Should().BeTrue("повторный запуск дату не сдвигает");
        Day(38);
        StartSchemeGrandfather.GraceActive.Should().BeFalse();
    }

    [Fact]
    public void Grace_Notice_OnlyOwnerOrAdmin_EachStageOnce_NoPrices()
    {
        AllModulesOff();
        Day(0);
        StartSchemeGrandfather.Capture(freshInstall: false);

        User("cashier", "9");
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().BeNull("кассир плашку не видит");
        User("owner", "7");
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().Be("start", "кассир плашку не «съел»: после обновления её видит владелец");
        var text = StartSchemeGrandfather.NoticeText();
        text.Should().Contain("12.01.2027").And.Contain("Ревизия").And.Contain("Сотрудники и доступы");
        text.Should().NotContain("сом", "без цен");
        StartSchemeGrandfather.MarkNoticeShown("start");
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().BeNull("в тот же день не повторяется");

        Day(22); // осталось 8 дней
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().BeNull();
        Day(23); // 7 дней
        User("admin", "8");
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().Be("d7");
        StartSchemeGrandfather.MarkNoticeShown("d7");
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().BeNull();
        Day(29); // 1 день
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().Be("d1");
        StartSchemeGrandfather.MarkNoticeShown("d1");
        Restart(); // показанное переживает перезапуск
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().BeNull();
        Day(31);
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().BeNull("срок вышел — плашки нет");
    }

    [Fact]
    public void Grace_Notice_NothingToSay_WhenToolsAreOpenAnyway()
    {
        // сервер модули склада не присылает — «Старт» их и так не закрывает: плашка не нужна
        Modules(false);
        Day(0);
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.GraceKeptTools().Should().NotContain(PaidTool.WhRevision);
        SetPlan("standard", "Стандарт");
        StartSchemeGrandfather.GraceKeptTools().Should().BeEmpty("на «Стандарте» всё открыто — плашка о сроке не нужна");
        StartSchemeGrandfather.NoticeStageDueForCurrentUser().Should().BeNull();
    }

    [Fact]
    public void Grace_KassaAndOwnerProgramsHaveSeparateTerms()
    {
        AllModulesOff();
        Day(0);
        StartProgram(KassaDir, owner: false);
        StartSchemeGrandfather.Capture(freshInstall: false);
        var kassaUntil = StartSchemeGrandfather.GraceUntil;

        Day(10);
        StartProgram(OwnerDir, owner: true);
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.GraceUntil.Should().Be(kassaUntil!.Value.AddDays(10), "у программы владельца свой снимок и свой срок");

        StartProgram(KassaDir, owner: false);
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.GraceUntil.Should().Be(kassaUntil, "срок кассы владельцем не сдвинут");
    }

    // ------------------------------------------------------------------ С-9: владелец в лимите сотрудников

    [Fact]
    public void StaffLimit_OwnerWithUnusualRoleName_IsNotCountedTwice()
    {
        User("owner", "7");
        // владелец на сервере назван «Директор» + один кассир; администратора добавить можно (3 человека)
        var staff = new (string? Id, string? RoleName)[] { ("7", "Директор"), ("12", "Кассир") };
        var roles = StartStaffLimit.RoleNames(staff);
        StartStaffLimit.Applies.Should().BeTrue();
        StartStaffLimit.Check(roles, "Администратор").Should().Be(StartStaffLimit.Verdict.Allowed);
        // без признака владельца (вошёл не он) прежний счёт: «Директор» — ещё один сотрудник, дошло бы до лимита
        StartStaffLimit.Check(StartStaffLimit.RoleNames(staff, ownerId: ""), "Администратор").Should().Be(StartStaffLimit.Verdict.LimitReached);
    }

    [Fact]
    public void StaffLimit_OwnerFromCompany_IsFoundEvenWhenAdministratorIsSignedIn()
    {
        // 2026-12-13 (Н-4): добавляет администратор (вошёл не владелец) — владельца с ролью «Директор» всё равно не считаем дважды: id берём из данных компании
        User("admin", "12");
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = "Старт", Features = new List<string>(), OwnerId = "7" });
        var staff = new (string? Id, string? RoleName)[] { ("7", "Директор"), ("12", "Администратор") };
        StartStaffLimit.CompanyOwnerId().Should().Be("7");
        var roles = StartStaffLimit.RoleNames(staff);
        roles.Should().Contain("owner");
        StartStaffLimit.Check(roles, "Кассир").Should().Be(StartStaffLimit.Verdict.Allowed);
        // без id владельца в компании и вошёл не он — прежний счёт по названию роли (дошло бы до лимита)
        LastCompany.SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = "Старт", Features = new List<string>() });
        StartStaffLimit.Check(StartStaffLimit.RoleNames(staff), "Кассир").Should().Be(StartStaffLimit.Verdict.LimitReached);
    }

    [Fact]
    public void StaffLimit_OwnerFoundInStaffListBySystemRole_WhenCompanyHasNoField()
    {
        User("admin", "12");
        var staff = new (string? Id, string? RoleName)[] { ("7", "Директор"), ("12", "Администратор") };
        var ownerId = StartStaffLimit.OwnerIdInStaff(new (string? Id, string? RoleCode)[] { ("7", "owner"), ("12", "admin") });
        ownerId.Should().Be("7");
        var roles = StartStaffLimit.RoleNames(staff, StartStaffLimit.ResolveOwnerId(ownerId));
        StartStaffLimit.Check(roles, "Кассир").Should().Be(StartStaffLimit.Verdict.Allowed);
        StartStaffLimit.OwnerIdInStaff(new (string? Id, string? RoleCode)[] { ("12", "admin") }).Should().BeNull();
    }

    [Fact]
    public void CompanyDto_ParsesOwnerId_FromStringNumberOrObject()
    {
        foreach (var (json, expected) in new[]
        {
            ("{\"id\":\"c1\",\"owner_id\":\"7\"}", "7"),
            ("{\"id\":\"c1\",\"owner\":7}", "7"),
            ("{\"id\":\"c1\",\"owner\":{\"id\":\"u-9\",\"email\":\"x@y.kg\"}}", "u-9"),
            ("{\"id\":\"c1\",\"owner_user_id\":\"u-5\"}", "u-5"),
            ("{\"id\":\"c1\"}", null),
        })
        {
            using var doc = JsonDocument.Parse(json);
            NurMarketApiClient.ParseCompanyDto(doc.RootElement)!.OwnerId.Should().Be(expected, json);
        }
    }

    [Fact]
    public void StaffLimit_Texts_SayYourPlan_NotStart_InAllLanguages()
    {
        StartStaffLimit.LimitText(StartStaffLimit.Verdict.LimitReached).Should().NotContain("«Старт»").And.Contain("вашем тарифе");
        StartStaffLimit.LimitText(StartStaffLimit.Verdict.RoleTaken).Should().NotContain("«Старт»");
        StartStaffLimit.ServerLimitText().Should().NotContain("«Старт»").And.Contain("1 администратора").And.Contain("Стандарт");
    }

    // ------------------------------------------------------------------ 2026-12-26 (аудит «Старта», Б5): снимок — по компании

    [Fact]
    public void B5_Snapshot_BelongsToCompany_OtherCompanyOnThisPc_GetsNothing()
    {
        ConfigureEverything();
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.Legacy.Should().BeTrue();
        StartSchemeGrandfather.GraceActive.Should().BeTrue();

        var prefs = UserPreferences.Instance;
        prefs.LastDataAccountKey = AppPaths.CompanyKey("other-company-b5");
        StartSchemeGrandfather.Legacy.Should().BeFalse("новая компания на этом ПК — как новая установка");
        StartSchemeGrandfather.GraceActive.Should().BeFalse("30-дневная льгота чужой компании не переходит");
        StartSchemeGrandfather.LabelPrinter.Should().BeFalse();
        StartSchemeGrandfather.HiddenKept("kassa.restock").Should().BeFalse();
        StartSchemeGrandfather.ScalesCount.Should().Be(1);

        prefs.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        StartSchemeGrandfather.Legacy.Should().BeTrue("вернулись в свою компанию — всё как было");
    }

    [Fact]
    public void B5_OldSnapshotWithoutCompany_IsBoundToCurrentCompany_NothingLost()
    {
        File.WriteAllText(Path.Combine(_dir, "start-scheme-before.json"),
            "{\"V\":1,\"TakenAt\":\"2026-12-14 10:00\",\"FreshInstall\":false,\"LabelPrinter\":true,\"GraceFrom\":\"2026-12-13\",\"LastSeen\":\"2026-12-13\"}");
        StartSchemeGrandfather.Capture(freshInstall: false);
        StartSchemeGrandfather.LabelPrinter.Should().BeTrue("у действующего клиента обновление ничего не отнимает");
        StartSchemeGrandfather.Legacy.Should().BeTrue();
        File.ReadAllText(Path.Combine(_dir, "start-scheme-before.json")).Should().Contain(AppPaths.CompanyKey(CompanyId), "снимок привязан к компании этого ПК");

        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey("other-company-b5");
        StartSchemeGrandfather.LabelPrinter.Should().BeFalse();
    }
}
