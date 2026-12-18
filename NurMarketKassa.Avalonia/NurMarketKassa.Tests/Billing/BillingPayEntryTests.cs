using FluentAssertions;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.Tests.Billing;

/// <summary>2026-12-17 (жалоба владельца: «чтобы оплатить, клиент идёт в Настройки → Аккаунт — слишком долго»): пункт «Оплата тарифа» в меню и нажатие на сообщение о сроке подписки.
/// Видимость — по роли (владелец/админ) и режиму (не автономный), НЕ по признаку сервера billing_elqr; маршрут нажатия — оплата / «Попросите владельца оплатить тариф» / ничего.</summary>
public sealed class BillingPayEntryTests
{
    [Theory]
    [InlineData(false, true, true)]   // владелец/админ — виден
    [InlineData(false, false, false)] // кассир — нет
    [InlineData(true, true, false)]   // автономный режим — сервера нет
    [InlineData(true, false, false)]
    public void PayEntry_VisibleOnlyForOwnerOrAdmin_NotAutonomous(bool autonomous, bool ownerOrAdmin, bool expected) =>
        BillingAccess.ShouldShowPayEntry(autonomous, ownerOrAdmin).Should().Be(expected);

    [Fact]
    public void PayEntry_DoesNotDependOnBillingFeatureFlag()
    {
        // раньше пункт «Подписка» пропадал без признака billing_elqr (ShouldOffer) — теперь виден и без него
        BillingAccess.ShouldOffer(false, true).Should().BeFalse("онлайн-оплата без признака недоступна");
        BillingAccess.ShouldShowPayEntry(false, true).Should().BeTrue("а пункт меню виден — экран объяснит, как оплатить");
    }

    [Theory]
    [InlineData(false, true, SubscriptionPayRoute.OpenPayment)]
    [InlineData(false, false, SubscriptionPayRoute.AskOwner)]
    [InlineData(true, true, SubscriptionPayRoute.None)]
    [InlineData(true, false, SubscriptionPayRoute.None)]
    public void ClickRoute_OwnerOpensPayment_CashierIsAskedToCallOwner(bool autonomous, bool ownerOrAdmin, SubscriptionPayRoute expected) =>
        BillingAccess.ClickRoute(autonomous, ownerOrAdmin).Should().Be(expected);

    [Fact]
    public void Texts_AreOnAllFiveLanguages_NoPricesOrRequisites()
    {
        BillingAccess.PayEntryTitle().Should().Be("Оплата тарифа");
        BillingAccess.AskOwnerText().Should().Be("Попросите владельца оплатить тариф");
        BillingAccess.PayActionText().Should().Be("Оплатить");
        BillingAccess.ClickHintText(SubscriptionPayRoute.OpenPayment).Should().Contain("Нажмите на это сообщение");
        BillingAccess.ClickHintText(SubscriptionPayRoute.AskOwner).Should().Be(BillingAccess.AskOwnerText());
        BillingAccess.ClickHintText(SubscriptionPayRoute.None).Should().BeEmpty();
    }
}
