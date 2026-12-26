using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-28 (решение владельца): редактор этикеток ценников — «Стандарт» и выше бесплатно, «Старт» — платный (замок по addons сервера kassa-labeleditor или ключу).
/// Нет списка addons (не загружен / нет связи / ошибка) — не блокируем. Заменяет тест 27.11 «открыт на любом тарифе».
/// Список addons подаётся через файл кэша server-addons.json во временной папке (как после перезапуска), сети нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class LabelEditorTariffTests : IDisposable
{
    private const string CompanyId = "c-label-tariff";

    private readonly CompanyDto? _previousCompany = CompanyInfoService.LastCompany;
    private readonly string? _previousAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly string? _previousPlan = UserPreferences.Instance.LastKnownPlanName;
    private readonly string? _previousPlanCode = UserPreferences.Instance.LastKnownPlanCode; // 2026-12-26 (Б1): тариф прошлого входа — по компании
    private readonly string? _previousPlanKey = UserPreferences.Instance.LastKnownPlanCompanyKey;
    private readonly bool _previousKey = UserPreferences.Instance.IsKeyUnlocked("labeleditor");
    private readonly string? _previousDesigns = UserPreferences.Instance.LabelDesignsJson;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-lbl-" + Guid.NewGuid().ToString("N")[..8]);

    public LabelEditorTariffTests()
    {
        Directory.CreateDirectory(_dir);
        ServerAddons.DirOverride = _dir;
        ServerAddons.ResetMemory(); // «списка addons ещё нет»
        UserPreferences.Instance.LastDataAccountKey = AppPaths.CompanyKey(CompanyId);
        // 2026-12-26 (Б1): тариф, сохранённый прошлым тестом этой же компании (RememberPlan пишет имя, код и ключ), не наследуется.
        UserPreferences.Instance.LastKnownPlanName = null;
        UserPreferences.Instance.LastKnownPlanCode = null;
        UserPreferences.Instance.LastKnownPlanCompanyKey = null;
        UserPreferences.Instance.LabelEditorUnlocked = false; // только ключ; серверная часть берётся из списка
        UserPreferences.Instance.LabelDesignsJson = null; // своих сохранённых шаблонов нет
    }

    private static void SetPlan(string? plan) =>
        typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!
            .SetValue(null, new CompanyDto { Id = CompanyId, SubscriptionPlanName = plan });

    /// <summary>Список addons компании уже получен: <paramref name="itemsJson"/> — тело массива items.</summary>
    private void LoadAddons(string itemsJson, string? account = null)
    {
        var json = "{\"v\":1,\"account\":\"" + (account ?? AppPaths.CompanyKey(CompanyId)) + "\",\"loadedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\",\"items\":[" + itemsJson + "]}";
        File.WriteAllText(Path.Combine(_dir, "server-addons.json"), json);
        ServerAddons.ReloadFromDiskForStand();
    }

    [Theory]
    [InlineData("Стандарт")]
    [InlineData("Бизнес")]
    public void Standard_and_above_is_open_even_without_the_addon(string plan)
    {
        SetPlan(plan);
        LoadAddons(""); // список загружен, labeleditor в нём нет

        TariffGate.LabelEditorAvailable.Should().BeTrue($"редактор этикеток входит в тариф «{plan}»");
    }

    [Fact]
    public void Standard_with_tariff_addon_is_open()
    {
        SetPlan("Стандарт");
        LoadAddons("{\"code\":\"kassa-labeleditor\",\"active\":true,\"source\":\"tariff\"}");

        TariffGate.LabelEditorAvailable.Should().BeTrue();
    }

    [Fact]
    public void Start_without_addon_is_locked()
    {
        SetPlan("Старт");
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}"); // список есть, редактора в нём нет

        TariffGate.LabelEditorAvailable.Should().BeFalse("на «Старте» редактор платный");
    }

    [Fact]
    public void Start_with_inactive_addon_is_locked()
    {
        SetPlan("Старт");
        LoadAddons("{\"code\":\"kassa-labeleditor\",\"active\":false}");

        TariffGate.LabelEditorAvailable.Should().BeFalse();
    }

    // 2026-12-26 (аудит «Старта», Б4, коммит 210a3f6a): source "tariff" отсюда перенесён в тест ниже — на самом «Старте» «входит в тариф» дополнение kassa-* не открывает.
    [Theory]
    [InlineData("addon")]
    [InlineData("trial")]
    [InlineData("key")]
    [InlineData("always")]
    public void Start_with_active_addon_of_any_source_is_open(string source)
    {
        SetPlan("Старт");
        LoadAddons("{\"code\":\"kassa-labeleditor\",\"active\":true,\"source\":\"" + source + "\"}");

        TariffGate.LabelEditorAvailable.Should().BeTrue($"addon активен (source={source})");
    }

    // 2026-12-26 (Б4): на «Старте» дополнение, включённое сервером «тарифом» / «по умолчанию» / «по старым условиям», редактор не открывает (StartPlanPolicy.IgnoresAddonSource).
    [Theory]
    [InlineData("tariff")]
    [InlineData("default")]
    [InlineData("legacy")]
    public void Start_with_addon_included_by_tariff_is_locked(string source)
    {
        SetPlan("Старт");
        LoadAddons("{\"code\":\"kassa-labeleditor\",\"active\":true,\"source\":\"" + source + "\"}");

        TariffGate.LabelEditorAvailable.Should().BeFalse($"на «Старте» source={source} — не покупка");
    }

    [Fact]
    public void Start_with_expired_addon_is_locked()
    {
        SetPlan("Старт");
        LoadAddons("{\"code\":\"kassa-labeleditor\",\"active\":true,\"until\":\"2020-01-01\"}");

        TariffGate.LabelEditorAvailable.Should().BeFalse("срок вышел");
    }

    [Fact]
    public void Start_with_bought_key_is_open()
    {
        SetPlan("Старт");
        LoadAddons("");
        UserPreferences.Instance.LabelEditorUnlocked = true; // серийный ключ

        TariffGate.LabelEditorAvailable.Should().BeTrue();
    }

    [Fact]
    public void Start_with_saved_own_templates_keeps_the_editor()
    {
        // 2026-11-28 (правило владельца «не менять настройки и сохранение у клиентов при обновлении»): «Старт»-клиент, уже сохранявший свои шаблоны, редактор не теряет.
        SetPlan("Старт");
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}"); // список есть, редактора в нём нет
        TariffGate.LabelEditorAvailable.Should().BeFalse("без своих шаблонов замок на месте");

        UserPreferences.Instance.LabelDesignsJson = "{\"designs\":[{\"name\":\"Мой ценник\"}]}";
        TariffGate.LabelEditorAvailable.Should().BeTrue("есть сохранённые свои шаблоны — клиент уже пользовался редактором");

        UserPreferences.Instance.LabelDesignsJson = "  ";
        TariffGate.LabelEditorAvailable.Should().BeFalse("пустая строка — шаблонов нет");
    }

    [Fact]
    public void Start_without_addons_list_is_open_so_offline_clients_are_not_blocked()
    {
        SetPlan("Старт"); // список не загружен (ResetMemory в конструкторе)

        TariffGate.LabelEditorAvailable.Should().BeTrue("нет данных — не блокируем");
    }

    [Fact]
    public void Start_with_cache_of_another_company_is_open()
    {
        SetPlan("Старт");
        LoadAddons("{\"code\":\"kassa-loyalty\",\"active\":true}", account: AppPaths.CompanyKey("c-other"));

        TariffGate.LabelEditorAvailable.Should().BeTrue("чужой кэш — для этой компании списка нет");
    }

    public void Dispose()
    {
        ServerAddons.DirOverride = null;
        ServerAddons.ResetMemory();
        typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, _previousCompany);
        UserPreferences.Instance.LastDataAccountKey = _previousAccount;
        UserPreferences.Instance.LastKnownPlanName = _previousPlan;
        UserPreferences.Instance.LastKnownPlanCode = _previousPlanCode;
        UserPreferences.Instance.LastKnownPlanCompanyKey = _previousPlanKey;
        UserPreferences.Instance.LabelEditorUnlocked = _previousKey;
        UserPreferences.Instance.LabelDesignsJson = _previousDesigns;
        try { Directory.Delete(_dir, true); } catch { }
    }
}
