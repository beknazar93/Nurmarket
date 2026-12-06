using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-04 (этап 3 «касса и программа владельца вместе»): правила ярлыка программы владельца — новая установка, действующий клиент,
/// нет связи, смена тарифа туда и обратно. Ярлыки — подставные, сети и настоящих папок нет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class OwnerShortcutFlowTests : IDisposable
{
    private static readonly PropertyInfo LastCompany = typeof(CompanyInfoService).GetProperty("LastCompany", BindingFlags.Public | BindingFlags.Static)!;
    private readonly CompanyDto? _company = CompanyInfoService.LastCompany;
    private readonly string? _plan = UserPreferences.Instance.LastKnownPlanName;
    private readonly TariffCatalog? _catalog = TariffApi.CachedCatalog;
    private readonly FakeHost _host = new();
    private bool _draft;

    public OwnerShortcutFlowTests()
    {
        TariffApi.SetCatalogForTests(null);
        ServerCapabilities.SetPlanForTests(null);
    }

    public void Dispose()
    {
        UserPreferences.Instance.LastKnownPlanName = _plan;
        LastCompany.SetValue(null, _company);
        ServerCapabilities.SetPlanForTests(null);
        TariffApi.SetCatalogForTests(_catalog);
    }

    internal sealed class FakeHost : IOwnerShortcutHost
    {
        public bool Supported { get; set; } = true;
        public bool CreatesMissingSilently { get; set; } = true;
        public bool ChoicePending { get; set; }
        public OwnerShortcutHistory History { get; set; }
        public bool Installed { get; set; }
        public bool OwnShortcutInstalled => Installed;
        public bool CreateFails { get; set; }
        public int Creates, Removes;
        public Dictionary<string, string> Notes { get; } = new();

        public bool Create()
        {
            if (CreateFails)
                return false;
            Creates++;
            Installed = true;
            History = OwnerShortcutHistory.Created;
            return true;
        }

        public void Remove()
        {
            Removes++;
            Installed = false;
            History = OwnerShortcutHistory.Refused;
        }

        public void MarkCreated() => History = OwnerShortcutHistory.Created;
        public void MarkSkippedByTariff() => History = OwnerShortcutHistory.SkippedByTariff;
        public void ClearChoicePending() => ChoicePending = false;
        public string? ReadNote(string name) => Notes.GetValueOrDefault(name);

        public void WriteNote(string name, string? value)
        {
            if (value is null)
                Notes.Remove(name);
            else
                Notes[name] = value;
        }
    }

    private OwnerShortcutWindow Step(OwnerPlanKind plan, bool ownerOrAdmin = true, string company = "c:1") =>
        OwnerShortcutFlow.Step(_host, plan, company, ownerOrAdmin, () => _draft);

    private static void Online(string name, string? serverCode = null)
    {
        LastCompany.SetValue(null, new CompanyDto { Id = "c-shortcut", SubscriptionPlanName = name, Features = new List<string>() });
        ServerCapabilities.SetPlanForTests(serverCode is null ? null
            : new PlanInfo(serverCode, name, new Dictionary<string, string>(), new Dictionary<string, string>(), null,
                new PlanLimits(null, null, null), null, null));
    }

    [Theory]
    [InlineData("Старт", null, OwnerPlanKind.KassaSections)]
    [InlineData("Мини", null, OwnerPlanKind.KassaSections)]
    [InlineData("Прайм", "custom", OwnerPlanKind.KassaSections)]
    [InlineData("Стандарт", "standard", OwnerPlanKind.Full)]
    [InlineData("Корпорация", null, OwnerPlanKind.Unrecognized)]
    [InlineData("Корпорация", "business", OwnerPlanKind.Full)]
    [InlineData("Стандарт", "start", OwnerPlanKind.Unknown)] // один ответ уже новый, другой старый — не решаем
    public void Confirmed_plan_comes_from_server_answers(string name, string? code, OwnerPlanKind expected)
    {
        Online(name, code);
        OwnerShortcutFlow.ConfirmedPlan().Should().Be(expected);
    }

    [Fact]
    public void Cached_plan_without_server_answer_is_unknown()
    {
        UserPreferences.Instance.LastKnownPlanName = "Стандарт";
        LastCompany.SetValue(null, null);
        OwnerShortcutFlow.ConfirmedPlan().Should().Be(OwnerPlanKind.Unknown);
        Online("");
        OwnerShortcutFlow.ConfirmedPlan().Should().Be(OwnerPlanKind.Unknown);
    }

    [Fact]
    public void New_install_without_connection_decides_nothing_and_decides_later()
    {
        _host.ChoicePending = true;
        Step(OwnerPlanKind.Unknown).Should().Be(OwnerShortcutWindow.None);
        _host.ChoicePending.Should().BeTrue();
        _host.History.Should().Be(OwnerShortcutHistory.None);
        _host.Notes.Should().BeEmpty();
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.AskChoice);
    }

    [Fact]
    public void New_install_on_start_creates_nothing_and_asks_nothing()
    {
        _host.ChoicePending = true;
        Step(OwnerPlanKind.KassaSections).Should().Be(OwnerShortcutWindow.None);
        _host.ChoicePending.Should().BeFalse();
        _host.History.Should().Be(OwnerShortcutHistory.SkippedByTariff);
        _host.Creates.Should().Be(0);
        Step(OwnerPlanKind.KassaSections).Should().Be(OwnerShortcutWindow.None);
    }

    [Theory]
    [InlineData(OwnerPlanKind.Full)]
    [InlineData(OwnerPlanKind.Unrecognized)]
    public void New_install_on_other_plan_asks_as_before(OwnerPlanKind plan)
    {
        _host.ChoicePending = true;
        Step(plan, ownerOrAdmin: false).Should().Be(OwnerShortcutWindow.AskChoice);
        _host.ChoicePending.Should().BeTrue("пока не ответили");
        _host.Creates.Should().Be(0);
    }

    [Theory]
    [InlineData(OwnerShortcutHistory.Refused)]
    [InlineData(OwnerShortcutHistory.Created)]
    public void Earlier_choice_is_not_revisited(OwnerShortcutHistory history)
    {
        _host.ChoicePending = true;
        _host.History = history;
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None);
        _host.ChoicePending.Should().BeFalse();
        _host.History.Should().Be(history);
        _host.Creates.Should().Be(0);
    }

    [Fact]
    public void Existing_client_on_start_with_shortcut_is_offered_removal_and_nothing_changes_by_itself()
    {
        _host.History = OwnerShortcutHistory.Created;
        _host.Installed = true;
        Step(OwnerPlanKind.KassaSections, ownerOrAdmin: false).Should().Be(OwnerShortcutWindow.None, "кассиру не предлагаем");
        Step(OwnerPlanKind.KassaSections).Should().Be(OwnerShortcutWindow.OfferRemoval);
        _host.Installed.Should().BeTrue();
        _host.Removes.Should().Be(0);
        _host.Notes[OwnerShortcutFlow.RemovalOfferedNote] = "shown";
        Step(OwnerPlanKind.KassaSections).Should().Be(OwnerShortcutWindow.None, "один раз");
    }

    [Theory]
    [InlineData(OwnerShortcutHistory.Created, true)]
    [InlineData(OwnerShortcutHistory.Refused, false)]
    public void Existing_client_on_standard_is_untouched(OwnerShortcutHistory history, bool installed)
    {
        _host.History = history;
        _host.Installed = installed;
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None);
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None);
        _host.Creates.Should().Be(0);
        _host.Removes.Should().Be(0);
        _host.Installed.Should().Be(installed);
    }

    [Fact]
    public void Missing_shortcut_on_standard_is_created_silently_as_before_but_not_on_linux()
    {
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None);
        _host.Creates.Should().Be(1);
        var linux = new FakeHost { CreatesMissingSilently = false };
        OwnerShortcutFlow.Step(linux, OwnerPlanKind.Full, "c:1", true, () => false).Should().Be(OwnerShortcutWindow.None);
        linux.Creates.Should().Be(0);
    }

    [Fact]
    public void Upgrade_after_new_install_on_start_creates_shortcut_once_and_downgrade_removes_nothing()
    {
        _host.ChoicePending = true;
        Step(OwnerPlanKind.KassaSections);
        Step(OwnerPlanKind.Unknown).Should().Be(OwnerShortcutWindow.None, "нет связи — не смена тарифа");
        _host.Creates.Should().Be(0);

        Step(OwnerPlanKind.Full, ownerOrAdmin: false).Should().Be(OwnerShortcutWindow.None, "окно ждёт владельца");
        _host.Creates.Should().Be(1);
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.Upgraded);
        _host.Notes[OwnerShortcutFlow.UpgradeNote].Should().Be(OwnerShortcutFlow.UpgradeCreated);
        _host.Notes.Remove(OwnerShortcutFlow.UpgradeNote);
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None);

        Step(OwnerPlanKind.KassaSections).Should().Be(OwnerShortcutWindow.OfferRemoval, "теперь он действующий с ярлыком");
        _host.Installed.Should().BeTrue();
        _host.Removes.Should().Be(0);
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None, "ярлык есть, черновика нет");
        _host.Creates.Should().Be(1);
    }

    [Theory]
    [InlineData(OwnerShortcutHistory.Refused)]  // «Убрать ярлык» / «только касса»
    [InlineData(OwnerShortcutHistory.Created)]  // был и удалён руками
    public void Upgrade_does_not_return_shortcut_the_person_removed(OwnerShortcutHistory history)
    {
        _host.History = history;
        Step(OwnerPlanKind.KassaSections);
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None);
        _host.Creates.Should().Be(0);
    }

    [Fact]
    public void Upgrade_with_kassa_draft_warns_even_when_shortcut_exists()
    {
        _host.History = OwnerShortcutHistory.Created;
        _host.Installed = true;
        Step(OwnerPlanKind.KassaSections);
        _draft = true;
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.Upgraded);
        _host.Notes[OwnerShortcutFlow.UpgradeNote].Should().Be(OwnerShortcutFlow.UpgradeDraftOnly);
        _host.Creates.Should().Be(0);
    }

    [Fact]
    public void Another_company_on_the_same_computer_is_not_a_plan_change()
    {
        _host.History = OwnerShortcutHistory.Created;
        _host.CreatesMissingSilently = false;
        Step(OwnerPlanKind.KassaSections, company: "c:start");
        _host.History = OwnerShortcutHistory.None;
        Step(OwnerPlanKind.Full, company: "c:other").Should().Be(OwnerShortcutWindow.None);
        _host.Creates.Should().Be(0);
    }

    [Fact]
    public void Failed_creation_is_retried()
    {
        _host.ChoicePending = true;
        Step(OwnerPlanKind.KassaSections);
        _host.CreateFails = true;
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None);
        _host.CreateFails = false;
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.Upgraded);
        _host.Creates.Should().Be(1);
    }

    [Fact]
    public void Unsupported_host_is_never_touched()
    {
        _host.Supported = false;
        _host.ChoicePending = true;
        Step(OwnerPlanKind.Full).Should().Be(OwnerShortcutWindow.None);
        _host.ChoicePending.Should().BeTrue();
    }
}
