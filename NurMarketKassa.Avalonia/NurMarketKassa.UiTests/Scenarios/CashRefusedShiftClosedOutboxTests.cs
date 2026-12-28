using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.UiTests.Scenarios;

/// <summary>2026-12-28 (аудит денег/остатков, п. 4): внесение/изъятие с отказом сервера «смена закрыта» раньше висело красной строкой в «Неотправленном» вечно
/// (Remove => false), хотя текст велит внести операцию на сайте. Теперь владелец/админ может убрать такую строку (кассир — нет); операция остаётся в журнале смены
/// с отметкой «внесена вручную» и больше не отправляется. Отказ «нет права» убрать нельзя.</summary>
[Collection("UiScenarios")]
public sealed class CashRefusedShiftClosedOutboxTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly List<string> _ops = new();
    private readonly OutboxService _svc = new();
    private readonly Action<string> _savedAudit = OutboxService.Audit;
    private readonly List<string> _audit = new();

    public CashRefusedShiftClosedOutboxTests()
    {
        _svc.Register(new CashOperationsOutboxSource());
        OutboxService.Audit = _audit.Add;
    }

    public void Dispose()
    {
        foreach (var id in _ops)
            ShiftCashOperationsStore.Remove(id);
        PosApp.ActiveShiftId = _savedShift;
        OutboxService.Audit = _savedAudit;
        _svc.ClearSources();
    }

    private CashOperationModel Add(string type, decimal amount, string refusal)
    {
        var op = new CashOperationModel { Type = type, Kind = CashOperationModel.ResolveKind(type), Amount = amount, Cashier = "cashier-1", Comment = "тест п.4" };
        ShiftCashOperationsStore.Append(op);
        _ops.Add(op.Id);
        ShiftCashOperationsStore.MarkRefused([op.Id], refusal, "cashier-1", "server text");
        return op;
    }

    private OutboxItem Item(string id) => new CashOperationsOutboxSource().Snapshot().Single(i => i.Id == id);

    [Fact]
    public void ShiftClosed_refusal_can_be_removed_by_admin_only_and_stays_in_journal()
    {
        var shift = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        var op = Add("Изъятие", 1500m, CashFlowRefusalPolicy.ShiftClosedCode);
        var item = Item(op.Id);
        item.Status.Should().Be(OutboxStatus.Error);
        item.CanRemove.Should().BeTrue("«смена закрыта» — операцию вносят на сайте, строку можно убрать");

        var cashier = _svc.Remove(item.Key, new OutboxAccess(false, "Кассир", "cashier-1"));
        cashier.Done.Should().BeFalse("кассиру убирать деньги из очереди нельзя");
        ShiftCashOperationsStore.PendingAll().Should().Contain(p => p.Id == op.Id);

        var admin = _svc.Remove(item.Key, new OutboxAccess(true, "Владелец", "owner-1"));
        admin.Done.Should().BeTrue();
        ShiftCashOperationsStore.PendingAll().Should().NotContain(p => p.Id == op.Id, "больше не отправляется");
        ShiftCashOperationsStore.LoadAll().Should().Contain(o => o.Id == op.Id, "в журнале смены операция остаётся");
        ShiftCashOperationsStore.SumsForShift(shift).Withdrawals.Should().Be(1500m);
        ShiftCashOperationsStore.NetForShift(shift).Should().Be(-1500m, "2026-12-28: изъятие «внесена вручную» в местном итоге смены вычитается — как и внесение прибавляется");
        _audit.Should().Contain(a => a.Contains("УБРАНО") && a.Contains("Владелец"), "кто и когда — в журнал кассы");
    }

    [Fact]
    public void Forbidden_refusal_and_waiting_operation_cannot_be_removed()
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var forbidden = Add("Внесение", 200m, CashFlowRefusalPolicy.ForbiddenCode);
        Item(forbidden.Id).CanRemove.Should().BeFalse("нет права — чинят правами и «Повторить», а не убирают");
        _svc.Remove(Item(forbidden.Id).Key, new OutboxAccess(true, "Владелец")).Done.Should().BeFalse();
        ShiftCashOperationsStore.MarkEnteredManually(forbidden.Id).Should().BeFalse();

        var waiting = new CashOperationModel { Type = "Внесение", Kind = CashOperationKind.Deposit, Amount = 50m, Cashier = "cashier-1" };
        ShiftCashOperationsStore.Append(waiting);
        _ops.Add(waiting.Id);
        Item(waiting.Id).CanRemove.Should().BeFalse();
        ShiftCashOperationsStore.MarkEnteredManually(waiting.Id).Should().BeFalse("без отказа «смена закрыта» отметку не ставим");
    }

    [Fact]
    public void Confirm_text_says_entered_manually_in_five_languages()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UserPreferences.Instance.Language = lang;
                OutboxText.RemoveCashEnteredManuallyConfirm.Should().NotBeNullOrWhiteSpace().And.NotBe(OutboxText.RemoveConfirm);
            }
            UserPreferences.Instance.Language = AppLanguage.Russian;
            OutboxText.RemoveCashEnteredManuallyConfirm.Should().StartWith("Операция внесена вручную");
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }
}
