using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.UiTests.Scenarios;

/// <summary>2026-11-26 (владелец: «при внесении и изъятии на аналитике покажется только изъятие, а внесение исчезает»): журнал кассы (cash_history.json)
/// хранит внесение и изъятие «Прочее 1 000» одной смены ОБЕИМИ записями; суммы смены, суммы по статьям (окно закрытия) и «Касса:» в шапке видят обе, итого 0.
/// Журнал — во временной папке данных тестов.</summary>
[Collection("UiScenarios")]
public sealed class CashDrawerLocalTotalsTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly List<string> _ops = new();

    // 2026-12-24 (аудит кассы №9, задача 2): записи журнала кассы этой проверки убираются — раньше «Внесение/Изъятие Прочее 1 000» оставались неотправленными
    // в общей временной папке и попадали в снимки «Неотправленное» и «История смен» следующих проверок (падали не всегда — от порядка).
    public void Dispose()
    {
        foreach (var id in _ops)
            ShiftCashOperationsStore.Remove(id);
        PosApp.ActiveShiftId = _savedShift;
    }

    private static CashOperationModel Op(string type, decimal amount) => new()
    {
        Type = type,
        Kind = CashOperationModel.ResolveKind(type),
        Amount = amount,
        Cashier = "тест",
        Reason = "Прочее",
        Comment = "Прочее — тест",
        ArticleKey = CashArticles.OtherKey,
        ArticleRu = "Прочее",
        ArticleComment = "тест",
    };

    [Fact]
    public void SameShift_DepositAndWithdrawal_Other1000_LocalTotalsKeepBoth_NetZero()
    {
        var shift = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        var deposit = Op("Внесение", 1000m);
        var withdrawal = Op("Изъятие", 1000m);

        ShiftCashOperationsStore.Append(deposit);
        ShiftCashOperationsStore.Append(withdrawal);
        _ops.AddRange([deposit.Id, withdrawal.Id]);

        var (deposits, withdrawals) = ShiftCashOperationsStore.SumsForShift(shift);
        deposits.Should().Be(1000m, "внесение не должно пропасть из сумм смены");
        withdrawals.Should().Be(1000m);
        ShiftCashOperationsStore.ArticleSumsForShift(shift, withdrawal: false).Should().ContainSingle().Which.Amount.Should().Be(1000m);
        ShiftCashOperationsStore.ArticleSumsForShift(shift, withdrawal: true).Should().ContainSingle().Which.Amount.Should().Be(1000m,
            "«Прочее» внесением и «Прочее» изъятием считаются раздельно, не схлопываются");
        ShiftCashOperationsStore.NetForShift(shift).Should().Be(0m, "внесено 1 000 и изъято 1 000 — «Касса:» в шапке не меняется");
        ShiftCashOperationsStore.LoadAll().Where(o => o.Id == deposit.Id || o.Id == withdrawal.Id).Should().HaveCount(2);
    }

    // 2026-12-28 (аудит денег/остатков, п. 2): перевод денег пишется в журнал смены сразу «отправленным» — ни одного мгновения в неотправленных,
    // иначе фоновая отправка (ShiftCashFlowSync.PushPendingAsync) успевала отправить его на сервер вторым движением.
    [Fact]
    public void Transfer_AppendSynced_NeverPending_AndNotCountedTwice()
    {
        var shift = Guid.NewGuid().ToString();
        PosApp.ActiveShiftId = shift;
        var withdrawal = new CashOperationModel { Id = "transfer-" + Guid.NewGuid().ToString("N"), Type = "Изъятие", Kind = CashOperationKind.Withdrawal, Amount = 700m, Cashier = "тест", Comment = "Перевод №tr-1" };
        var deposit = new CashOperationModel { Id = "transfer-" + Guid.NewGuid().ToString("N"), Type = "Внесение", Kind = CashOperationKind.Deposit, Amount = 300m, Cashier = "тест", Comment = "Перевод №tr-2" };
        _ops.AddRange([withdrawal.Id, deposit.Id]);

        ShiftCashOperationsStore.AppendSynced(withdrawal, "tr-1", "cash_transfer_out");
        ShiftCashOperationsStore.AppendSynced(deposit, "tr-2", ShiftCashOperationsStore.ShiftDrawerInflowKind);

        ShiftCashOperationsStore.PendingAll().Should().NotContain(p => p.Id == withdrawal.Id || p.Id == deposit.Id, "перевод уже учтён сервером — отправлять нечего");
        ShiftCashOperationsStore.PendingForShift(shift).Should().BeEmpty();
        ShiftCashOperationsStore.PendingShiftIds().Should().NotContain(shift);
        ShiftCashOperationsStore.NetForShift(shift).Should().Be(0m, "сервер уже учёл перевод в expected_cash — местная запись не вычитается и не прибавляется второй раз");
        ShiftCashOperationsStore.SumsForShift(shift).Should().Be((300m, 700m), "в журнале смены перевод виден");
        FluentActions.Invoking(() => ShiftCashOperationsStore.AppendSynced(Op("Изъятие", 1m), " ", null)).Should().Throw<ArgumentException>();
    }
}
