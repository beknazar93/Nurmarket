using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-10 (аудит 10.12, «утечки окон»): ClosedSectionLeakTests проверяет разделы программы владельца, а диалоги кассира (оплата, смена, возврат, долг, корзины, история) открываются
/// сотни раз за смену — каждый закрытый диалог обязан уйти из памяти (нет подписки на статическое событие, таймера, кэша с замыканием). Диалог создаётся так же, как в каталоге снимков,
/// показывается, закрывается; затем сборки мусора; слабая ссылка обязана очиститься. Красный тест называет цепочку удержания (Harness/HeapPath.cs).</summary>
public sealed class ClosedCashierDialogLeakTests
{
    private static readonly string[] Dialogs =
    [
        "checkout", "open-shift", "close-shift", "return-sale", "pay-debt", "shift-details", "sale-success", "cash-history", "deferred-carts", "services", "stock-transfer",
    ];

    public static IEnumerable<object[]> Names() => Dialogs.Select(d => new object[] { d });

    [AvaloniaTheory]
    [MemberData(nameof(Names))]
    public async Task ClosedDialog_IsCollected(string name)
    {
        await TestHost.WarmAsync();
        UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var weak = OpenAndClose(name);
        if (Collected(weak))
            return;
        var target = weak.Target;
        Assert.Fail($"Диалог «{name}» остался в памяти после закрытия и сборок мусора — его кто-то держит (подписка на статическое событие, таймер, анимация, кэш)."
                    + Environment.NewLine + (target is null ? "(объект собрался во время поиска)" : HeapPath.Find(target)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndClose(string name)
    {
        Window? dialog = ScreenCatalog.Get(name).Create();
        dialog.Show();
        UiShot.Settle(6, 30);
        var weak = new WeakReference(dialog);
        dialog.Close();
        dialog = null;
        UiShot.Settle(3, 20);
        return weak;
    }

    private static bool Collected(WeakReference weak)
    {
        for (var i = 0; i < 40; i++)
        {
            UiShot.Settle(2, 50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (!weak.IsAlive)
                return true;
        }
        return false;
    }
}
