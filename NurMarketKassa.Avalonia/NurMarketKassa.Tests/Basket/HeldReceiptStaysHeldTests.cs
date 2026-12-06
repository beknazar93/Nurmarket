using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.Tests.Basket;

// 2026-12-03 (отзыв клиента: «после другой продажи касса возвращается в отложенный чек, и при спешке его продают вместе с новым»):
// настройка «Отложенный чек остаётся отложенным, пока не откроют сами» — по умолчанию выключена.
[Collection("UserPreferences")] // 2026-12-05: меняет общее состояние (настройки, язык, статические подмены) — не параллельно
public sealed class HeldReceiptStaysHeldTests : IDisposable
{
    private readonly bool _was = UserPreferences.Instance.HeldReceiptStaysHeld;

    public void Dispose() => UserPreferences.Instance.HeldReceiptStaysHeld = _was;

    private static string? Field(BasketPanelViewModel vm, string name) =>
        (string?)typeof(BasketPanelViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm);

    private static void SetField(BasketPanelViewModel vm, string name, string? value) =>
        typeof(BasketPanelViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, value);

    /// <summary>То же, что делает оплата: запоминаются оплаченный и предыдущий чек, корзина оплаченного очищается.</summary>
    private static void PayActive(BasketVmHarness h)
    {
        SetField(h.Vm, "_paidSessionId", Field(h.Vm, "_activeSessionId"));
        SetField(h.Vm, "_paidSessionPreviousId", Field(h.Vm, "_previousSessionId"));
        h.Cart.ResetForNewReceipt();
        h.Vm.RefreshFromCart();
        h.Vm.ReturnToPrimaryReceiptIfSecondary();
    }

    [Theory]
    [InlineData(false, 1)] // как раньше: касса возвращается в чек, из которого открыли второй
    [InlineData(true, 0)]  // настройка включена: остаётся пустой чек, прежний открывает кассир
    public void AfterPayingAnotherReceipt_TheUnfinishedOne_OpensOnlyWhenSettingIsOff(bool stays, int linesAfterPay)
    {
        UserPreferences.Instance.HeldReceiptStaysHeld = stays;
        using var h = new BasketVmHarness();
        h.AddProduct("p1", "Хлеб", 30);
        h.Vm.NewReceiptCommand.Execute(null);
        h.AddProduct("p2", "Молоко", 80);

        PayActive(h);

        h.Vm.LineCount.Should().Be(linesAfterPay);
        if (stays)
            h.Vm.ReceiptTabs.Should().HaveCount(2, "чек с товаром остаётся своей вкладкой");
    }

    [Fact]
    public void WithSettingOn_PaidSecondaryTab_GivesWayToAnotherEmptyTab_NotToTheFilledOne()
    {
        UserPreferences.Instance.HeldReceiptStaysHeld = true;
        using var h = new BasketVmHarness();
        h.AddProduct("p1", "Хлеб", 30);           // основной — с товаром
        h.Vm.NewReceiptCommand.Execute(null);
        h.AddProduct("p2", "Молоко", 80);

        PayActive(h);
        h.AddProduct("p3", "Сок", 90);            // следующий покупатель — в пустом чеке, не поверх отложенного

        h.Vm.LineCount.Should().Be(1);
        h.Vm.Total.Should().Be(90);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DeferredQueue_IsOpenedByItself_OnlyWhenSettingIsOff(bool stays, bool opens)
    {
        UserPreferences.Instance.HeldReceiptStaysHeld = stays;
        var id = "held-stays-" + Guid.NewGuid().ToString("N");
        DeferredCartsStore.Add(new DeferredCartEntry { Id = id, Label = "Чек", SavedAt = DateTimeOffset.Now.AddDays(-400), CartJson = "{\"items\":[]}" });
        try
        {
            var next = BasketPanelViewModel.NextDeferredAfterSale();

            (next != null).Should().Be(opens);
            DeferredCartsStore.LoadAll().Should().Contain(x => x.Id == id, "сама очередь не меняется");
        }
        finally
        {
            DeferredCartsStore.RemoveIds(new[] { id });
        }
    }

    [Fact]
    public void Setting_IsOffByDefault() => new UserPreferences().HeldReceiptStaysHeld.Should().BeFalse("обновление не должно менять поведение у клиентов");
}
